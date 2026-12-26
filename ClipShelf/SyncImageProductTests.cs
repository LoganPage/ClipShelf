using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipShelf.SyncTransport;

namespace ClipShelf;

// sync-image-and-selective-v1 §4 and §7 in the product: isolated history and sync state; the
// caller captures and restores the real clipboard around the whole sync self-test.
internal static class SyncImageProductTests
{
    internal static byte[] TestPng(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255; }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return NativeClipboard.EncodePng(bitmap);
    }

    public static async Task RunAsync(string root, List<Guid> keyIds, Action<bool, string> check, Func<Action, Task> clipboardAction, Func<Func<bool>, Task> until, Window window)
    {
        var store = new HistoryStore(Path.Combine(root, "image-product"));
        store.Settings.WatchScreenshots = false; store.Settings.LaunchAtLogin = false; store.Settings.GlobalHotKey = "Ctrl+Alt+Shift+F22";
        store.Settings.SyncEnabled = true; store.Settings.SyncPort = 0; store.Settings.SyncDeviceName = "Windows image test";
        store.Settings.SyncWriteReceivedToClipboard = true;
        check(store.Settings.SyncText && store.Settings.SyncImages && store.Settings.SyncSkipSensitive && !store.Settings.SyncSkipNumericCodes &&
              store.Settings.SyncExcludedApps.SequenceEqual(SyncContentFilter.DefaultExcludedApps), "Selective sync defaults match §4.2");
        await using var service = new SyncService(store, Application.Current.Dispatcher, () => new SyncProductTests.FakeDiscovery());
        await service.ApplyAsync(); keyIds.Add(service.DeviceId!.Value);
        await using var peer = new TransportNode(Path.Combine(root, "image-peer"), "Mac image peer"); keyIds.Add(peer.Identity.DeviceId);
        var peerImages = new List<IncomingImage>(); var peerTexts = new List<IncomingText>();
        peer.ImportImageAsync = (image, _) => { lock (peerImages) peerImages.Add(image); return Task.CompletedTask; };
        peer.ImportTextAsync = (text, _) => { lock (peerTexts) peerTexts.Add(text); return Task.CompletedTask; };
        service.Confirm = (_, _) => Task.FromResult(true); peer.Confirm = (_, _) => Task.FromResult(true);
        await service.OpenPairingAsync();
        await peer.PairAsync("127.0.0.1", service.ListeningPort);
        await until(() => service.PairedDevices.Count == 1);
        await service.ClosePairingAsync();
        using var stop = new CancellationTokenSource();
        var connection = peer.ConnectAsync("127.0.0.1", service.ListeningPort, stop.Token);
        var active = service.Node!;
        await until(() => active.IsConnected(peer.Identity.DeviceId));
        using var integration = new WindowsIntegration(window, store, manageStartup: false);
        integration.ClipboardTextStoredAsync = service.ClipboardStoredAsync;
        integration.ClipboardImageStoredAsync = service.ClipboardImageStoredAsync;
        service.WriteReceivedImageAsync = (png, ct) => integration.CopyReceivedImageAsync(png, ct);
        try
        {
            await clipboardAction(() => Clipboard.SetText("aws_access_key_id = AKIAIOSFODNN7EXAMPLE"));
            await until(() => store.Items.Any(i => i.Text?.Contains("AKIAIOSFODNN7EXAMPLE") == true));
            await Task.Delay(250);
            check(service.LastSkipReason == "aws-key" && peerTexts.Count == 0, "Sensitive clipboard text enters history but is not sent");
            await service.ClipboardStoredAsync(new ClipItem { Kind = ClipKind.Text, Text = "copied in a password manager", Title = "x" }, "keepassxc.exe");
            check(service.LastSkipReason == "excluded-app", "Text captured while an excluded app is in front is not sent");
            await clipboardAction(() => Clipboard.SetText("ordinary synced text"));
            await until(() => active.AcknowledgedThrough(peer.Identity.DeviceId) == 1);
            check(peerTexts.Single().Text == "ordinary synced text" && peerTexts.Single().Sequence == 1, "Filtered content consumed no sequence: the next sent text is sequence 1");

            var cloud = new DataObject(); cloud.SetData(DataFormats.UnicodeText, "cloud opt-out text");
            cloud.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
            await clipboardAction(() => Clipboard.SetDataObject(cloud, true)); await Task.Delay(300);
            check(store.Items.All(i => i.Text != "cloud opt-out text"), "CanUploadToCloudClipboard = 0 content is neither recorded nor sent");
            var history = new DataObject(); history.SetData(DataFormats.UnicodeText, "history opt-out text");
            history.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
            await clipboardAction(() => Clipboard.SetDataObject(history, true)); await Task.Delay(300);
            check(store.Items.All(i => i.Text != "history opt-out text"), "CanIncludeInClipboardHistory = 0 content is neither recorded nor sent");

            byte[] outgoing = TestPng(40, 30, Colors.SeaGreen);
            var copied = new DataObject(); copied.SetData("PNG", new MemoryStream(outgoing));
            await clipboardAction(() => Clipboard.SetDataObject(copied, true));
            await until(() => { lock (peerImages) return peerImages.Count == 1; });
            var stored = store.Items.First(i => i.Kind == ClipKind.Image && i.SyncEventId is null);
            byte[] storedPng = File.ReadAllBytes(stored.ImagePath!);
            check(peerImages[0].Png.AsSpan().SequenceEqual(storedPng) && peerImages[0].Width == 40 && peerImages[0].Height == 30,
                "Captured clipboard image is sent as the PNG stored in history");

            int imagesBefore = store.Items.Count(i => i.Kind == ClipKind.Image);
            byte[] incoming = TestPng(24, 16, Colors.OrangeRed);
            var sent = peer.SendImage(incoming, 24, 16);
            await until(() => peer.AcknowledgedThrough(active.Identity.DeviceId) == sent.Sequence);
            var received = store.Items.Single(i => i.Kind == ClipKind.Image && i.SyncEventId == sent.EventId);
            check(received.SyncSourceDeviceName == "Mac image peer" && File.ReadAllBytes(received.ImagePath!).AsSpan().SequenceEqual(incoming),
                "Received image is in history with its source device and identical PNG bytes");
            check(new HistoryStore(store.DirectoryPath).Items.Any(i => i.SyncEventId == sent.EventId), "Received image history is durable before the ACK");
            await until(() => Clipboard.ContainsData("PNG"));
            check(Clipboard.ContainsData("PNG") && Clipboard.ContainsData(DataFormats.Dib), "Received image is written to the clipboard as PNG and DIB");
            await Task.Delay(400);
            check(store.Items.Count(i => i.Kind == ClipKind.Image) == imagesBefore + 1 && peerImages.Count == 1,
                "Writing the received image is not captured again and is not sent back");

            store.Settings.SyncImages = false; await service.ApplyAsync();
            await until(() => active.IsConnected(peer.Identity.DeviceId));
            await Task.Delay(300);
            await until(() => active.IsConnected(peer.Identity.DeviceId));
            var skipped = peer.SendImage(TestPng(8, 8, Colors.Navy), 8, 8);
            var after = peer.SendText("text after an image the receiver declined");
            await until(() => peer.AcknowledgedThrough(active.Identity.DeviceId) == after.Sequence);
            check(store.Items.All(i => i.SyncEventId != skipped.EventId) && store.Items.Any(i => i.SyncEventId == after.EventId),
                "With images off the image is skipped and the following text still arrives");
            check(active.ReceivedThrough(peer.Identity.DeviceId) == after.Sequence, "Receive watermark stays continuous across the skipped image");
        }
        finally
        {
            stop.Cancel();
            try { await connection; } catch (Exception) { }
        }
    }
}
