using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using ClipShelf.SyncTransport;
using SyncProtocolContract;

// sync-image-and-selective-v1 §6 vectors and must-reject cases, plus the §8 two-node flow.
// Isolated state directories and loopback only; no history, clipboard or LAN traffic.
internal static class ImageSyncTests
{
    private const string Vector1Hex = "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d4944415478da63f8cfc0f01f00050001ff56c72f0d0000000049454e44ae426082";
    internal static readonly byte[] Vector1 = Convert.FromHexString(Vector1Hex);

    public static async Task Run(Func<string, TransportNode> node, Action<bool, string> check, Func<Func<bool>, string, Task> eventually, string temp)
    {
        await Vectors(check);
        Rejections(check, temp);
        Sensitive(check);
        await Draft2(check, temp);
        await EndToEnd(node, check, eventually);
        await UndeclaredCapability(node, check, eventually);
        await SkipPersistedAcrossSessions(node, check, eventually);
    }

    private static async Task Vectors(Action<bool, string> check)
    {
        check(Vector1.Length == 70, "6.1 vector 1: byteLength = 70");
        check(Convert.ToBase64String(Vector1) == "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP4z8DwHwAFAAH/VscvDQAAAABJRU5ErkJggg==", "6.1 vector 1: base64");
        check(ImageCodec.Hash(Vector1) == "sha256:255fa6d2c647329ca9745ba2260e135e7896452ef83cc6423e419118e6344d91", "6.1 vector 1: contentHash");
        check(ImageCodec.ChunkCount(Vector1.Length) == 1, "6.1 vector 1: chunkCount = 1");
        var size = await ImageCodec.DecodePngAsync(Vector1, default);
        check(size == (1, 1), "6.1 vector 1: decodes to width 1, height 1");
        var chunk = (ImageChunkMessage)ImageCodec.Decode(ImageCodec.Encode(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), 0, Vector1));
        check(chunk.Data.AsSpan().SequenceEqual(Vector1), "6.1 vector 1: chunk round-trips through imageChunk");

        byte[] v2 = new byte[1_572_869];
        for (int i = 0; i < v2.Length; i++) v2[i] = (byte)(i % 251);
        check(ImageCodec.Hash(v2) == "sha256:373556e7611444c23612012ee9ed3fe4e0e02396240546569228e0fd714d65de", "6.1 vector 2: contentHash");
        check(ImageCodec.ChunkCount(v2.Length) == 3, "6.1 vector 2: chunkCount = 3");
        int[] lengths = [786432, 786432, 5], base64 = [1048576, 1048576, 8];
        for (int i = 0; i < 3; i++)
        {
            var part = ImageCodec.Chunk(v2, i);
            check(part.Length == lengths[i] && Convert.ToBase64String(part.Span).Length == base64[i], $"6.1 vector 2: chunk {i} is {lengths[i]} bytes, Base64 {base64[i]}");
        }
        byte[] frame = ImageCodec.Encode(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), 0, ImageCodec.Chunk(v2, 0).Span);
        check(frame.Length <= ProtocolConstants.MaxFrameBytes, "6.1 vector 2: a full chunk frame fits the 1,200,000-byte frame limit");
        var header = Header(v2.Length, 3, hash: ImageCodec.Hash(v2));
        using var assembler = new ImageAssembler(header, Path.Combine(Path.GetTempPath(), "ClipShelf.Image.Tests." + Guid.NewGuid().ToString("N")));
        for (int i = 0; i < 3; i++) assembler.Add(new ImageChunkMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, header.EventId, i, ImageCodec.Chunk(v2, i).ToArray()));
        check(assembler.Finish().AsSpan().SequenceEqual(v2), "6.1 vector 2: three chunks reassemble to the original bytes");
    }

    private static ImageEventMessage Header(int length, int count, string? hash = null, int width = 1, int height = 1) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), Guid.NewGuid(), 1, DateTimeOffset.UtcNow, hash ?? ImageCodec.Hash(Vector1), length, count, width, height);

    private static byte[] EventJson(string format = "png", long byteLength = 70, int chunkCount = 1, int width = 1, int height = 1) =>
        System.Text.Encoding.UTF8.GetBytes("{\"protocolVersion\":1,\"messageType\":\"imageEvent\",\"messageId\":\"" + Guid.NewGuid() + "\",\"sentAtUtc\":\"2026-11-20T08:00:00.000Z\",\"body\":{" +
            "\"eventId\":\"" + Guid.NewGuid() + "\",\"originDeviceId\":\"" + Guid.NewGuid() + "\",\"sequence\":42,\"capturedAtUtc\":\"2026-11-20T08:00:00.000Z\"," +
            "\"contentHash\":\"" + ImageCodec.Hash(Vector1) + "\",\"payload\":{\"format\":\"" + format + "\",\"byteLength\":" + byteLength + ",\"chunkCount\":" + chunkCount + ",\"width\":" + width + ",\"height\":" + height + "}}}");

    private static string? Code(Action action)
    {
        try { action(); return null; }
        catch (ProtocolException e) { return e.Code; }
    }

    private static void Rejections(Action<bool, string> check, string temp)
    {
        check(ImageCodec.Decode(EventJson()) is ImageEventMessage, "valid imageEvent header decodes");
        check(Code(() => ImageCodec.Decode(EventJson(chunkCount: 2))) == "invalid_message", "reject: chunkCount does not match byteLength");
        check(Code(() => ImageCodec.Decode(EventJson(format: "jpeg"))) == "invalid_message", "reject: format is not png");
        check(Code(() => ImageCodec.Decode(EventJson(byteLength: 0, chunkCount: 0))) == "invalid_message", "reject: byteLength is 0");
        check(Code(() => ImageCodec.Decode(EventJson(byteLength: 33_554_433, chunkCount: 43))) == "invalid_message", "reject: byteLength above 33,554,432");
        string dir = Path.Combine(temp, "image-reject");
        byte[] two = new byte[ImageCodec.ChunkBytes + 10];
        ImageChunkMessage Chunk(ImageEventMessage h, int index, byte[] data) => new(Guid.NewGuid(), DateTimeOffset.UtcNow, h.EventId, index, data);
        {
            var h = Header(two.Length, 2, ImageCodec.Hash(two)); using var a = new ImageAssembler(h, dir);
            check(Code(() => a.Add(Chunk(h, 1, new byte[10]))) == "invalid_message", "reject: chunk index skipped");
        }
        {
            var h = Header(two.Length, 2, ImageCodec.Hash(two)); using var a = new ImageAssembler(h, dir);
            a.Add(Chunk(h, 0, two[..ImageCodec.ChunkBytes]));
            check(Code(() => a.Add(Chunk(h, 0, two[..ImageCodec.ChunkBytes]))) == "invalid_message", "reject: chunk index repeated");
        }
        {
            var h = Header(two.Length, 2, ImageCodec.Hash(two)); using var a = new ImageAssembler(h, dir);
            check(Code(() => a.Add(Chunk(h, 0, new byte[ImageCodec.ChunkBytes - 1]))) == "invalid_message", "reject: non-last chunk is not 786,432 bytes");
        }
        {
            var h = Header(two.Length, 2, ImageCodec.Hash(two)); using var a = new ImageAssembler(h, dir);
            a.Add(Chunk(h, 0, two[..ImageCodec.ChunkBytes]));
            var ack = new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), 1);
            check(Code(() => a.Add(ack)) == "invalid_message", "reject: another frame between chunks");
        }
        {
            var h = Header(Vector1.Length, 1, ImageCodec.Hash(two)); using var a = new ImageAssembler(h, dir);
            a.Add(Chunk(h, 0, Vector1));
            check(Code(() => a.Finish()) == "content_hash_mismatch", "reject: hash mismatch after all chunks arrive");
        }
        check(!Directory.Exists(dir) || Directory.GetFiles(dir).Length == 0, "rejected transfers leave no partial files");
        check(Code(() => ImageCodec.Decode(System.Text.Encoding.UTF8.GetBytes("{\"protocolVersion\":1,\"messageType\":\"imageChunk\",\"messageId\":\"" + Guid.NewGuid() +
            "\",\"sentAtUtc\":\"2026-11-20T08:00:00.000Z\",\"body\":{\"eventId\":\"" + Guid.NewGuid() + "\",\"index\":0,\"data\":\"iVBO Rw==\"}}"))) == "invalid_message", "reject: Base64 containing whitespace");
    }

    // Minimal two-frame APNG built from vector 1: acTL + fcTL before IDAT, then fcTL + fdAT for frame 2.
    internal static byte[] Apng()
    {
        static uint Crc(byte[] data)
        {
            uint c = 0xFFFFFFFF;
            foreach (byte b in data) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
            return ~c;
        }
        static byte[] Chunk(string type, byte[] body)
        {
            var typed = System.Text.Encoding.ASCII.GetBytes(type).Concat(body).ToArray();
            var length = BitConverter.GetBytes((uint)body.Length).Reverse(); var crc = BitConverter.GetBytes(Crc(typed)).Reverse();
            return length.Concat(typed).Concat(crc).ToArray();
        }
        static byte[] U32(uint v) => BitConverter.GetBytes(v).Reverse().ToArray();
        static byte[] Fctl(uint sequence) => U32(sequence).Concat(U32(1)).Concat(U32(1)).Concat(U32(0)).Concat(U32(0)).Concat(new byte[] { 0, 1, 0, 10, 0, 0 }).ToArray();
        byte[] idat = Vector1[(8 + 25 + 8)..(8 + 25 + 8 + 13)]; // the 13-byte zlib stream of vector 1
        return Vector1[..(8 + 25)]
            .Concat(Chunk("acTL", U32(2).Concat(U32(0)).ToArray()))
            .Concat(Chunk("fcTL", Fctl(0)))
            .Concat(Vector1[(8 + 25)..(8 + 25 + 25)]) // original IDAT chunk = default image and frame 1
            .Concat(Chunk("fcTL", Fctl(1)))
            .Concat(Chunk("fdAT", U32(2).Concat(idat).ToArray()))
            .Concat(Vector1[^12..]).ToArray();
    }

    private static async Task Draft2(Action<bool, string> check, string temp)
    {
        check(ImageCodec.Decode(EventJson(width: 10000, height: 5000)) is ImageEventMessage { Width: 10000, Height: 5000 }, "draft-2 2.1: header 10000×5000 accepted");
        check(Code(() => ImageCodec.Decode(EventJson(width: 10000, height: 5001))) == "invalid_message", "draft-2 2.1: header 10000×5001 rejected (over 50,000,000 px)");
        check(Code(() => ImageCodec.Decode(EventJson(width: 16384, height: 16384))) == "invalid_message", "draft-2 2.1: header 16384×16384 rejected (over 50,000,000 px)");
        var on = new SyncFilterSettings(true, true, true, false, SyncContentFilter.DefaultExcludedApps);
        check(SyncContentFilter.ImageBlockedReason(1000, 10000, 5000, null, on) is null && SyncContentFilter.ImageBlockedReason(1000, 10000, 5001, null, on) == "too-large",
            "draft-2 4.1: a capture over 50,000,000 px enters history but produces no event");
        byte[] apng = Apng();
        check(apng.AsSpan().IndexOf("acTL"u8) > 0 && apng.AsSpan().IndexOf("fdAT"u8) > 0, "draft-2 2.3: APNG fixture has acTL and fdAT");
        check(await ImageCodec.DecodePngAsync(apng, default) == (1, 1), "draft-2 2.3: APNG default image decodes and matches the declared size");
        var header = new ImageEventMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), Guid.NewGuid(), 1, DateTimeOffset.UtcNow, ImageCodec.Hash(apng), apng.Length, 1, 1, 1);
        using (var assembler = new ImageAssembler(header, Path.Combine(temp, "apng")))
        {
            assembler.Add(new ImageChunkMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, header.EventId, 0, apng));
            check(assembler.Finish().AsSpan().SequenceEqual(apng), "draft-2 2.3: APNG bytes are kept exactly as received");
        }
        Task<(int, int)>[] concurrent = Enumerable.Range(0, 4).Select(_ => ImageCodec.DecodePngAsync(Vector1, default)).ToArray();
        check((await Task.WhenAll(concurrent)).All(r => r == (1, 1)), "draft-2 2.1: concurrent decode requests are serialized and all complete");

        // draft-2 §3 at the state level: a skip is persisted and a floor is not an ACK.
        string dir = Path.Combine(temp, "skip-state");
        Guid peer = Guid.NewGuid();
        ulong text, image;
        using (var store = new StateStore(dir))
        {
            store.Pair(new PairedDevice(peer, "peer", new string('a', 64), DateTimeOffset.UtcNow));
            text = store.Queue("before the image").Sequence;
            image = store.QueueImage(Vector1, 1, 1).Sequence;
            store.MarkSkipped(peer, image);
            check(store.Outbound(peer) == 0 && store.Pending(0).Length == 2, "draft-2 3: a skipped image does not advance the outbound watermark or drop the unacknowledged text before it");
        }
        using (var store = new StateStore(dir))
        {
            check(store.IsSkipped(peer, image) && !store.IsSkipped(peer, text), "draft-2 3: the per-peer skip survives a restart");
            store.Acknowledge(peer, new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, store.DeviceId, image));
            check(store.Outbound(peer) == image && store.Pending(0).Length == 0 && !store.IsSkipped(peer, image),
                "draft-2 3: only the peer's ACK advances the watermark and releases the events");
        }
    }

    private static void Sensitive(Action<bool, string> check)
    {
        (string Input, string? Rule, string Name)[] vectors =
        [
            ("-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXk=\n-----END OPENSSH PRIVATE KEY-----", "private-key", "OpenSSH private key block"),
            ("-----BEGIN PRIVATE KEY-----", "private-key", "BEGIN PRIVATE KEY"),
            ("-----BEGIN PUBLIC KEY-----", null, "BEGIN PUBLIC KEY"),
            ("aws_access_key_id = AKIAIOSFODNN7EXAMPLE", "aws-key", "aws_access_key_id = AKIA…"),
            ("AKIAIOSFODNN7EXAMPLEX", null, "AKIA key with one extra character"),
            ("token: ghp_" + new string('a', 36), "github-token", "ghp_ + 36 a"),
            ("ghp_" + new string('a', 35), null, "ghp_ + 35 a"),
            ("github_pat_11ABCDEFG0123456789_abcdefghijklmnop", "github-token", "github_pat_ token"),
            ("sk-ant-api03-" + new string('x', 30), "secret-key", "sk-ant-api03- + 30 x"),
            ("my-sk-" + new string('x', 30), null, "my-sk- + 30 x"),
            ("task-" + new string('x', 30), null, "task- + 30 x"),
            ("sk_live_" + new string('x', 24), "stripe-key", "sk_live_ key"),
            ("xoxb-123456789012-abcdefghij", "slack-token", "xoxb- token"),
            ("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "jwt", "JWT"),
            ("4111 1111 1111 1111", "card", "4111 1111 1111 1111"),
            ("4111-1111-1111-1112", null, "4111-1111-1111-1112 (Luhn fails)"),
            ("订单号 4111111111111111", null, "订单号 + card number"),
            ("13800138000", null, "13800138000"),
            ("123456", null, "123456 with numeric codes off"),
            ("https://example.com/sk-short", null, "https://example.com/sk-short"),
        ];
        foreach (var (input, rule, name) in vectors)
            check(SyncContentFilter.SensitiveRule(input) == rule, $"6.2 {name} -> {rule ?? "no match"}");
        check(SyncContentFilter.SensitiveRule("123456", true) == "numeric-code", "6.2 123456 with numeric codes on -> blocked");
        var on = new SyncFilterSettings(true, true, true, false, SyncContentFilter.DefaultExcludedApps);
        check(SyncContentFilter.TextBlockedReason("hello", "keepassxc.EXE", on) == "excluded-app", "excluded app matches the exe name case-insensitively");
        check(SyncContentFilter.TextBlockedReason("hello", null, on) is null, "unknown foreground app counts as not listed");
        check(SyncContentFilter.TextBlockedReason("AKIAIOSFODNN7EXAMPLE", null, on with { SkipSensitive = false }) is null, "sensitive rules apply only when that setting is on");
        check(SyncContentFilter.TextBlockedReason("hello", null, on with { SyncText = false }) == "text-off", "sync text off produces no text event");
        check(SyncContentFilter.ImageBlockedReason(70, 16385, 1, null, on) == "too-large" && SyncContentFilter.ImageBlockedReason(70, 1, 1, null, on with { SyncImages = false }) == "images-off",
            "images above 16384 px or with images off are not sent");
    }

    // Random pixels keep the PNG large: 1100x1100 RGBA is about 4.8 MB.
    internal static async Task<byte[]> NoisePng(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4]; Random.Shared.NextBytes(pixels);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Rgba8, Windows.Graphics.Imaging.BitmapAlphaMode.Straight, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        byte[] png = new byte[stream.Size]; stream.Seek(0);
        await stream.ReadAsync(png.AsBuffer(), (uint)png.Length, Windows.Storage.Streams.InputStreamOptions.None);
        return png;
    }

    private static async Task EndToEnd(Func<string, TransportNode> node, Action<bool, string> check, Func<Func<bool>, string, Task> eventually)
    {
        await using var a = node("Image-A");
        await using var b = node("Image-B");
        var received = new List<(string Kind, string Hash)>();
        b.ImportImageAsync = (image, _) => { lock (received) received.Add(("image", ImageCodec.Hash(image.Png))); return Task.CompletedTask; };
        b.ImportTextAsync = (text, _) => { lock (received) received.Add(("text", text.ContentHash)); return Task.CompletedTask; };
        a.Confirm = (_, _) => Task.FromResult(true); b.Confirm = (_, _) => Task.FromResult(true);
        b.OpenPairingWindow(); var listening = b.ListenAsync(0); int port = b.ListeningPort;
        await a.PairAsync("127.0.0.1", port);
        await eventually(() => b.PairedDevices.Count == 1, "image pair established");
        byte[] large = await NoisePng(1100, 1100);
        check(large.Length > 2 * 1024 * 1024, "8 large screenshot fixture is above 2 MiB (" + large.Length + " bytes)");
        using var stop = new CancellationTokenSource();
        var connection = a.ConnectAsync("127.0.0.1", port, stop.Token);
        await eventually(() => a.ActiveSessions == 1 && b.ActiveSessions == 1, "image session established");
        var e1 = a.SendImage(Vector1, 1, 1);
        var e2 = a.SendImage(large, 1100, 1100);
        var apng = a.SendImage(Apng(), 1, 1);
        var e3 = a.SendText("after two images");
        await eventually(() => a.AcknowledgedThrough(b.Identity.DeviceId) == e3.Sequence, "8 vector 1 PNG, large PNG, APNG and text acknowledged");
        lock (received)
            check(received.Select(r => r.Hash).SequenceEqual([e1.ContentHash, e2.ContentHash, apng.ContentHash, e3.ContentHash]) && received.Select(r => r.Kind).SequenceEqual(["image", "image", "image", "text"]),
                "8 receiver gets image, image, APNG, text in order with matching hashes");
        check(!Directory.EnumerateFiles(a.Store.OutboxDirectory).Any(), "acknowledged images are removed from the sender outbox");
        check(!Directory.Exists(b.Store.IncomingDirectory) || !Directory.EnumerateFiles(b.Store.IncomingDirectory).Any(), "receiver leaves no temporary image data");
        string state = File.ReadAllText(Path.Combine(Path.GetDirectoryName(a.Store.OutboxDirectory)!, "sync-state.json"));
        check(!state.Contains("iVBORw0KGgo"), "state file never contains image bytes");

        int skippedEvents = 0; a.ImageSkipped += _ => Interlocked.Increment(ref skippedEvents);
        b.ImageSyncEnabled = false; // Closes the session; the dialer reconnects with B's new Hello.
        await eventually(() => a.ActiveSessions == 1 && b.ActiveSessions == 1 && a.IsConnected(b.Identity.DeviceId), "8 reconnect after receiver turns image sync off");
        int before; lock (received) before = received.Count;
        var e4 = a.SendImage(Vector1, 1, 1);
        var e5 = a.SendText("text after skipped image");
        await eventually(() => a.AcknowledgedThrough(b.Identity.DeviceId) == e5.Sequence, "8 text after a skipped image is acknowledged");
        lock (received) check(received.Count == before + 1 && received[^1].Hash == e5.ContentHash, "8 skipped image is not delivered; the following text is");
        check(b.ReceivedThrough(a.Identity.DeviceId) == e5.Sequence && e4.Sequence + 1 == e5.Sequence, "8 receiver watermark stays continuous across the skipped image");
        check(Volatile.Read(ref skippedEvents) == 1, "3 sender reports the image skipped for a peer without image");
        stop.Cancel(); try { await connection; } catch (OperationCanceledException) { }
        await b.DisposeAsync(); await listening;
    }

    // draft-2 §3 in a session: an image recorded as skipped for a peer is not sent even after that peer
    // declares "image"; the following text arrives and the receive watermark stays continuous.
    private static async Task SkipPersistedAcrossSessions(Func<string, TransportNode> node, Action<bool, string> check, Func<Func<bool>, string, Task> eventually)
    {
        await using var a = node("Image-E");
        await using var b = node("Image-F");
        int images = 0; var texts = new List<string>();
        b.ImportImageAsync = (_, _) => { Interlocked.Increment(ref images); return Task.CompletedTask; };
        b.ImportTextAsync = (text, _) => { lock (texts) texts.Add(text.Text); return Task.CompletedTask; };
        a.Confirm = (_, _) => Task.FromResult(true); b.Confirm = (_, _) => Task.FromResult(true);
        b.OpenPairingWindow(); var listening = b.ListenAsync(0); int port = b.ListeningPort;
        await a.PairAsync("127.0.0.1", port);
        await eventually(() => b.PairedDevices.Count == 1, "skip test pair established");
        var image = a.SendImage(Vector1, 1, 1);
        a.Store.MarkSkipped(b.Identity.DeviceId, image.Sequence); // as if an earlier session sent its floor and dropped before the ACK
        var after = a.SendText("after a previously skipped image");
        using var stop = new CancellationTokenSource();
        var connection = a.ConnectAsync("127.0.0.1", port, stop.Token);
        await eventually(() => a.AcknowledgedThrough(b.Identity.DeviceId) == after.Sequence, "draft-2 3: session after a recorded skip is acknowledged");
        check(Volatile.Read(ref images) == 0 && texts.SequenceEqual(["after a previously skipped image"]), "draft-2 3: a recorded skip is never resent, even to a peer that now declares image");
        check(b.ReceivedThrough(a.Identity.DeviceId) == after.Sequence, "draft-2 3: receiver watermark stays continuous across the recorded skip");
        stop.Cancel(); try { await connection; } catch (OperationCanceledException) { }
        await b.DisposeAsync(); await listening;
    }

    // Must-reject: an imageEvent reaching a device whose Hello did not declare "image".
    private static async Task UndeclaredCapability(Func<string, TransportNode> node, Action<bool, string> check, Func<Func<bool>, string, Task> eventually)
    {
        await using var a = node("Image-C");
        await using var b = node("Image-D");
        a.Confirm = (_, _) => Task.FromResult(true); b.Confirm = (_, _) => Task.FromResult(true);
        b.ImageSyncEnabled = false;
        b.OpenPairingWindow(); var listening = b.ListenAsync(0); int port = b.ListeningPort;
        await a.PairAsync("127.0.0.1", port);
        await eventually(() => b.PairedDevices.Count == 1, "capability test pair established");
        using var client = new TcpClient(); await client.ConnectAsync("127.0.0.1", port);
        using var ssl = new SslStream(client.GetStream(), false, (_, cert, _, _) => cert is not null);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "clipshelf", ClientCertificates = new X509CertificateCollection { a.Identity.Certificate },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ApplicationProtocols = [new("clipshelf-sync/1")]
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task Send(byte[] json) => await Wire.WriteAsync(ssl, json, ProtocolConstants.MaxFrameBytes, timeout.Token);
        async Task<object> Receive() => TransportControl.Decode(await Wire.ReadAsync(ssl, ProtocolConstants.MaxFrameBytes, timeout.Token));
        await Send(ProtocolCodec.Encode(new HelloMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, a.Identity.DeviceId, a.DeviceName, "test", [1], ["text", "image"])));
        var hello = (HelloMessage)await Receive();
        check(!hello.Capabilities.Contains("image"), "Hello omits image while image sync is off");
        _ = await Receive(); // initial ACK
        await Send(ProtocolCodec.Encode(new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, b.Identity.DeviceId, 0)));
        var header = new ImageEventMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), a.Identity.DeviceId, 1, DateTimeOffset.UtcNow, ImageCodec.Hash(Vector1), 70, 1, 1, 1);
        await Send(ImageCodec.Encode(header));
        var reply = await Receive();
        check(reply is ErrorMessage { Code: "unsupported_message_type" }, "reject: imageEvent without a declared image capability -> unsupported_message_type");
        bool closed = false;
        try { await Receive(); } catch (Exception e) when (e is IOException or EndOfStreamException or AuthenticationException or OperationCanceledException) { closed = true; }
        check(closed, "receiver disconnects after rejecting the image event");
        check(b.ReceivedThrough(a.Identity.DeviceId) == 0, "rejected image does not move the watermark");
        await b.DisposeAsync(); await listening;
    }
}
