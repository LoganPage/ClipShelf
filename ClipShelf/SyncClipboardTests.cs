using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using ClipShelf.SyncTransport;

namespace ClipShelf;

internal static class SyncClipboardTests
{
    internal static async Task RunAsync(string root, List<Guid> keyIds, Action<bool, string> check)
    {
        var store = new HistoryStore(Path.Combine(root, "auto-clipboard-product"), deferredPersistence: true);
        store.Settings.SyncEnabled = true; store.Settings.SyncPort = 0;
        store.Settings.WatchScreenshots = false; store.Settings.LaunchAtLogin = false;
        store.Settings.GlobalHotKey = "Ctrl+Alt+Shift+F20";
        check(!store.Settings.SyncWriteReceivedToClipboard, "Automatic received clipboard writing defaults off");
        await using var service = new SyncService(store, Application.Current.Dispatcher, () => new SyncProductTests.FakeDiscovery());
        service.Confirm = (_, _) => Task.FromResult(true);
        await service.ApplyAsync(); keyIds.Add(service.DeviceId!.Value);
        var active = service.Node!;
        await using var peer = new TransportNode(Path.Combine(root, "auto-clipboard-peer"), "Remote test peer");
        keyIds.Add(peer.Identity.DeviceId); peer.Confirm = (_, _) => Task.FromResult(true);
        await service.OpenPairingAsync(); await peer.PairAsync("127.0.0.1", service.ListeningPort);
        await Until(() => service.PairedDevices.Count == 1); await service.ClosePairingAsync();
        await ClipboardAction(() => Clipboard.SetText("clipboard before automatic write tests"));
        var owner = new Window { Width = 1, Height = 1, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        _ = new WindowInteropHelper(owner).EnsureHandle();
        using var integration = new WindowsIntegration(owner, store, manageStartup: false);
        int captured = 0, ownWrites = 0, outbound = 0;
        integration.ClipboardTextStoredAsync = async (item, app) => { captured++; await service.ClipboardStoredAsync(item, app); };
        service.WriteReceivedClipboardAsync = async (text, ct) =>
        {
            check(new HistoryStore(store.DirectoryPath).Items.Any(i => i.Text == text), "Automatic clipboard write happens only after history is durable");
            ownWrites++; return await integration.CopyReceivedTextAsync(text, ct);
        };
        using var client = new TcpClient(); await client.ConnectAsync("127.0.0.1", service.ListeningPort);
        using var ssl = new SslStream(client.GetStream(), false, (_, certificate, _, _) =>
        {
            if (certificate is null) return false;
            using var cert = new X509Certificate2(certificate);
            return DeviceIdentity.FingerprintOf(cert) == active.Identity.Fingerprint;
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "clipshelf", ClientCertificates = new X509CertificateCollection { peer.Identity.Certificate },
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ApplicationProtocols = [new("clipshelf-sync/1")]
            }, deadline.Token);
            await Write("hello", new { deviceId = peer.Identity.DeviceId.ToString("D"), deviceName = peer.DeviceName, appVersion = "test", supportedProtocolVersions = new[] { 1 }, capabilities = new[] { "text" } });
            _ = await Read(); _ = await Read();
            await Write("ack", new { originDeviceId = active.Identity.DeviceId.ToString("D"), acceptedThroughSequence = 0UL });
            var first = Event(1, "received with option off");
            uint before = NativeMethods.GetClipboardSequenceNumber();
            await WriteBytes(first.Bytes); await Ack(1);
            check(before == NativeMethods.GetClipboardSequenceNumber() && ownWrites == 0, "Option off keeps the original system clipboard unchanged");
            store.Settings.SyncWriteReceivedToClipboard = true; store.SaveSettings(); await store.FlushAsync();
            check(new HistoryStore(store.DirectoryPath).Settings.SyncWriteReceivedToClipboard, "Automatic clipboard preference survives deferred save/reload");
            var second = Event(2, "自动写入 👋\r\n  keep spaces  ");
            int count = store.Items.Count;
            await WriteBytes(second.Bytes); await Ack(2); await Task.Delay(150);
            check(Clipboard.GetText() == second.Text && ownWrites == 1, "Option on writes the exact received text to system clipboard");
            check(store.Items.Count == count + 1 && captured == 0 && outbound == 0, "Own received write creates no recaptured history or outgoing event");
            before = NativeMethods.GetClipboardSequenceNumber(); count = store.Items.Count;
            await WriteBytes(second.Bytes); await Ack(2);
            check(before == NativeMethods.GetClipboardSequenceNumber() && ownWrites == 1 && store.Items.Count == count, "Duplicate wire event never writes clipboard or imports again");
            await ClipboardAction(() => Clipboard.SetText("user copied something newer"));
            await Until(() => captured == 1);
            await DrainOutgoing(1);
            before = NativeMethods.GetClipboardSequenceNumber();
            await WriteBytes(second.Bytes); await Ack(2);
            await WriteBytes(first.Bytes); await Ack(2);
            check(Clipboard.GetText() == "user copied something newer" && before == NativeMethods.GetClipboardSequenceNumber() && ownWrites == 1,
                "Replaying old events cannot overwrite content copied by the user afterwards");
            check(outbound == 1 && captured == 1, "Only the user's genuine new clipboard capture produces a sending event");

            // Simulate the crash gap after durable history import, before the transport
            // checkpoint: replaying that same ID must still not overwrite a later copy.
            var third = Event(3, "history committed before transport checkpoint");
            await active.ImportTextAsync!(new(peer.Identity.DeviceId, peer.DeviceName, 3, third.Id, third.Hash, third.Text, DateTimeOffset.UtcNow), deadline.Token);
            check(ownWrites == 2, "A newly imported event may auto-write exactly once before its checkpoint");
            await ClipboardAction(() => Clipboard.SetText("user copied after simulated checkpoint gap"));
            await Until(() => captured == 2); await DrainOutgoing(2);
            before = NativeMethods.GetClipboardSequenceNumber();
            await WriteBytes(third.Bytes); await Ack(3);
            check(Clipboard.GetText() == "user copied after simulated checkpoint gap" && before == NativeMethods.GetClipboardSequenceNumber() && ownWrites == 2,
                "Saved history event ID prevents auto-write on crash-gap retransmission");
            check(store.Items.Count(i => i.SyncEventId == third.Id) == 1 && captured == 2 && outbound == 2, "Crash-gap replay neither duplicates history nor loops to peers");
        }
        finally { integration.Dispose(); owner.Close(); }

        async Task Write(string type, object body) => await WriteBytes(JsonSerializer.SerializeToUtf8Bytes(new
        {
            protocolVersion = 1, messageType = type, messageId = Guid.NewGuid().ToString("D"), sentAtUtc = Timestamp(), body
        }));
        async Task WriteBytes(byte[] bytes)
        {
            byte[] prefix = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)bytes.Length);
            await ssl.WriteAsync(prefix, deadline.Token); await ssl.WriteAsync(bytes, deadline.Token); await ssl.FlushAsync(deadline.Token);
        }
        async Task<JsonElement> Read()
        {
            byte[] prefix = new byte[4]; await ssl.ReadExactlyAsync(prefix, deadline.Token);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
            if (length is < 1 or > 1_200_000) throw new InvalidDataException("Test frame length rejected.");
            byte[] bytes = new byte[length]; await ssl.ReadExactlyAsync(bytes, deadline.Token);
            using var json = JsonDocument.Parse(bytes); return json.RootElement.Clone();
        }
        async Task Ack(ulong expected)
        {
            while (true)
            {
                var message = await Read(); string type = message.GetProperty("messageType").GetString()!;
                var body = message.GetProperty("body");
                if (type == "textEvent")
                {
                    outbound++;
                    await Write("ack", new { originDeviceId = active.Identity.DeviceId.ToString("D"), acceptedThroughSequence = body.GetProperty("sequence").GetUInt64() });
                }
                else if (type == "ack")
                {
                    check(body.GetProperty("acceptedThroughSequence").GetUInt64() == expected, "Received event checkpoint ACK " + expected); return;
                }
                else throw new InvalidDataException("Unexpected test wire message: " + type);
            }
        }
        async Task DrainOutgoing(int expected)
        {
            while (outbound < expected)
            {
                var message = await Read();
                if (message.GetProperty("messageType").GetString() != "textEvent") throw new InvalidDataException("Outgoing event expected.");
                outbound++;
                await Write("ack", new { originDeviceId = active.Identity.DeviceId.ToString("D"), acceptedThroughSequence = message.GetProperty("body").GetProperty("sequence").GetUInt64() });
            }
        }
        (Guid Id, string Text, string Hash, byte[] Bytes) Event(ulong sequence, string text)
        {
            Guid eventId = Guid.NewGuid();
            string hash = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("text\0" + text))).ToLowerInvariant();
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                protocolVersion = 1, messageType = "textEvent", messageId = Guid.NewGuid().ToString("D"), sentAtUtc = Timestamp(),
                body = new { eventId = eventId.ToString("D"), originDeviceId = peer.Identity.DeviceId.ToString("D"), sequence, capturedAtUtc = Timestamp(), contentHash = hash, payload = new { text } }
            });
            return (eventId, text, hash, bytes);
        }
    }
    private static string Timestamp() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
    private static async Task ClipboardAction(Action action)
    {
        for (int i = 0; ; i++) { try { action(); return; } catch (Exception) when (i < 8) { await Task.Delay(40 + i * 20); } }
    }
}
