using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SyncProtocolContract;

namespace ClipShelf.SyncTransport;

internal sealed record TransportTiming(TimeSpan HandshakeHello, TimeSpan PairExchange, TimeSpan PairConfirmation)
{
    public static TransportTiming Default { get; } = new(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
}

public sealed class TransportNode : IAsyncDisposable
{
    internal StateStore Store { get; }
    public DeviceIdentity Identity { get; }
    public string DeviceName { get; }
    public IReadOnlyList<PairedDevice> PairedDevices => Store.Peers;
    public event Action<ReceivedEvent>? Received;
    public event Action<Guid>? SessionClosed;
    public event Action<Guid>? PeerAuthenticated;
    public event Action? PairingChanged;
    public Func<IncomingText, CancellationToken, Task>? ImportTextAsync { get; set; }
    // Must persist the image file and history before returning; the ACK follows only after it (§2.4).
    public Func<IncomingImage, CancellationToken, Task>? ImportImageAsync { get; set; }
    internal Func<byte[], CancellationToken, Task<(int Width, int Height)>> DecodeImage { get; set; } = ImageCodec.DecodePngAsync;
    internal TimeSpan ImageChunkTimeout { get; set; } = TimeSpan.FromSeconds(60);
    private int imageSync = 1;
    // §1: Hello declares "image" only while enabled. A change reconnects sessions so the new Hello applies.
    public bool ImageSyncEnabled
    {
        get => Volatile.Read(ref imageSync) != 0;
        set
        {
            if (Interlocked.Exchange(ref imageSync, value ? 1 : 0) == (value ? 1 : 0)) return;
            lock (sessionGate) foreach (var session in sessions.Values.ToArray()) session.Close();
        }
    }
    public event Action<ReceivedEvent>? ImageSkipped;
    public IReadOnlyDictionary<Guid, PeerEndpoint> LastEndpoints => Store.Endpoints;
    public bool IsConnected(Guid peer) { lock (sessionGate) return sessions.Values.Any(s => s.Peer.DeviceId == peer && s.Ready); }
    public void RememberEndpoint(Guid peer, string host, int port) => Store.RememberEndpoint(peer, host, port);
    public void RemovePeer(Guid peer)
    {
        lock (sessionGate) foreach (var session in sessions.Values.Where(s => s.Peer.DeviceId == peer).ToArray()) session.Close();
        Store.RemovePeer(peer);
    }
    public event Action<Guid, string, string>? SessionReady;
    // Only stable diagnostic codes are exposed, never remote exception text or payloads.
    public event Action<string>? Diagnostic;
    public ConfirmPairing Confirm { get; set; } = (_, _) => Task.FromResult(false);
    private readonly TransportTiming timing;
    private readonly SemaphoreSlim receiving = new(1);
    private readonly SemaphoreSlim pairingSessionGate = new(1, 1);
    private readonly PairingWindow pairing = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<long, Task> workers = new();
    private readonly Dictionary<string, Session> sessions = [];
    private readonly object sessionGate = new();
    private TcpListener? listener;
    private volatile int listeningPort;
    private long workerId;
    private int disposed;
    public int ListeningPort => listeningPort;
    internal bool? SessionInitiatedByLocal(string fingerprint) { lock (sessionGate) return sessions.TryGetValue(fingerprint, out var session) ? session.Initiator : null; }
    public int ActiveSessions { get { lock (sessionGate) return sessions.Count; } }

    public TransportNode(string stateDirectory, string deviceName) : this(stateDirectory, deviceName, TransportTiming.Default) { }
    internal TransportNode(string stateDirectory, string deviceName, TransportTiming timing)
    {
        this.timing = timing;
        PairingSession.ValidateName(deviceName);
        DeviceName = deviceName;
        Store = new(stateDirectory);
        try { Identity = new(Store.DeviceId, !Store.IdentityInitialized); Store.MarkIdentityInitialized(); }
        catch { Store.Dispose(); throw; }
    }

    public void OpenPairingWindow() { pairing.Open(); PairingChanged?.Invoke(); }
    public void ClosePairingWindow() { pairing.Close(); PairingChanged?.Invoke(); }
    public void CancelConnections() { if (Volatile.Read(ref disposed) != 0) return; lifetime.Cancel(); listeningPort = 0; listener?.Stop(); lock (sessionGate) foreach (var session in sessions.Values.ToArray()) session.Close(); }
    public bool PairingEnabled => pairing.Active;
    public TimeSpan PairingRemaining => pairing.Remaining;
    public ReceivedEvent SendText(string text)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0 || lifetime.IsCancellationRequested, this);
        if (Store.Peers.Count == 0) throw new InvalidOperationException("Pair a device before queuing text.");
        var result = Store.Queue(text, requirePeer: true);
        lock (sessionGate) foreach (var session in sessions.Values.ToArray()) session.Wake();
        return result;
    }
    public ReceivedEvent SendImage(byte[] png, int width, int height)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0 || lifetime.IsCancellationRequested, this);
        if (Store.Peers.Count == 0) throw new InvalidOperationException("Pair a device before queuing images.");
        var result = Store.QueueImage(png, width, height, requirePeer: true);
        lock (sessionGate) foreach (var session in sessions.Values.ToArray()) session.Wake();
        return result;
    }
    public ulong AcknowledgedThrough(Guid peer) => Store.Outbound(peer);
    public ulong ReceivedThrough(Guid origin) => Store.Inbound(origin);

    public Task ListenAsync(int port = 53127, CancellationToken ct = default)
    {
        if (listener is not null) throw new InvalidOperationException("Already listening.");
        listener = new TcpListener(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, port);
        if (Socket.OSSupportsIPv6) listener.Server.DualMode = true;
        listener.Start();
        listeningPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        return Track(AcceptLoop(ct));
    }

    private async Task AcceptLoop(CancellationToken external)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(external, lifetime.Token);
        try
        {
            while (true)
            {
                TcpClient client = await listener!.AcceptTcpClientAsync(linked.Token);
                _ = Track(Handle(client, false, null, linked.Token));
            }
        }
        catch (Exception e) when (linked.IsCancellationRequested && e is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { listeningPort = 0; listener?.Stop(); }
    }

    private Task Track(Task task)
    {
        long id = Interlocked.Increment(ref workerId);
        workers[id] = task;
        _ = task.ContinueWith(completed => { workers.TryRemove(id, out _); }, TaskScheduler.Default);
        return task;
    }

    public Task PairAsync(string host, int port = 53127, CancellationToken ct = default) =>
        Track(Dial(host, port, PairingSession.Alpn, ct));

    // One connection, useful for embedding and deterministic testing. Reconnection is explicit below.
    public Task ConnectOnceAsync(string host, int port = 53127, CancellationToken ct = default) =>
        Track(Dial(host, port, Session.Alpn, ct));

    private async Task Dial(string host, int port, string alpn, CancellationToken ct, Guid? expectedPeer = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, linked.Token);
        await Handle(client, true, alpn, linked.Token, expectedPeer);
    }

    public Task ConnectAsync(string host, int port = 53127, CancellationToken ct = default) => Reconnect(host, port, null, ct);
    public Task ConnectPeerAsync(Guid peer, string host, int port, CancellationToken ct = default) => Reconnect(host, port, peer, ct);
    private async Task Reconnect(string host, int port, Guid? expectedPeer, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        int attempt = 0;
        while (!linked.IsCancellationRequested)
        {
            if (expectedPeer is Guid connectedPeer && IsConnected(connectedPeer))
            {
                attempt = 0;
                await Task.Delay(TimeSpan.FromSeconds(2), linked.Token);
                continue;
            }
            DateTimeOffset started = DateTimeOffset.UtcNow;
            try { await Track(Dial(host, port, Session.Alpn, linked.Token, expectedPeer)); }
            // Authentication/protocol errors never fall back or automatically retry.
            catch (AuthenticationException) { throw; }
            catch (AuthenticationFailure) { throw; }
            catch (ProtocolException) { throw; }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) when (!linked.IsCancellationRequested) { }
            catch (OperationCanceledException) when (!linked.IsCancellationRequested) { }
            if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(60)) attempt = 0;
            await Task.Delay(ReconnectDelay(attempt++), linked.Token);
        }
    }

    public static TimeSpan ReconnectDelay(int attempt)
    {
        double seconds = Math.Min(60, Math.Pow(2, Math.Clamp(attempt, 0, 6)));
        return TimeSpan.FromSeconds(Math.Min(60, seconds * (0.8 + Random.Shared.NextDouble() * 0.4)));
    }

    private async Task Handle(TcpClient client, bool initiator, string? requestedAlpn, CancellationToken ct, Guid? expectedPeer = null)
    {
        using (client)
        using (var ssl = new SslStream(client.GetStream(), false, (_, certificate, _, _) => ValidateCertificate(certificate, initiator, requestedAlpn)))
        {
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
            }
            catch (SocketException) { }
            long connectedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            bool pairingSession = requestedAlpn == PairingSession.Alpn;
            try
            {
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshake.CancelAfter(timing.HandshakeHello);
                var protocols = new List<SslApplicationProtocol> { new(Session.Alpn), new(PairingSession.Alpn) };
                if (initiator)
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = "clipshelf", ClientCertificates = new X509CertificateCollection { Identity.Certificate },
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        ApplicationProtocols = [new(requestedAlpn!)]
                    }, handshake.Token);
                else
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = Identity.Certificate, ClientCertificateRequired = true,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        ApplicationProtocols = protocols
                    }, handshake.Token);
                string alpn = System.Text.Encoding.ASCII.GetString(ssl.NegotiatedApplicationProtocol.Protocol.Span);
                pairingSession = alpn == PairingSession.Alpn;
                ValidateCipher(ssl);
                if (ssl.RemoteCertificate is null) throw new AuthenticationFailure("Missing peer certificate.");
                using var remote = new X509Certificate2(ssl.RemoteCertificate);
                string fingerprint = DeviceIdentity.FingerprintOf(remote);
                if (pairingSession)
                {
                    if (!initiator && !pairing.Active) throw new AuthenticationFailure("Pairing mode is closed.");
                    if (!await pairingSessionGate.WaitAsync(0, ct)) throw new AuthenticationFailure("Another pairing session is already active.");
                    try
                    {
                        if (!initiator && !pairing.Active) throw new AuthenticationFailure("Pairing mode is closed.");
                        await PairingSession.RunAsync(ssl, Identity, DeviceName, fingerprint, initiator, Store, Confirm, ct, timing);
                        lock (sessionGate)
                            foreach (var stale in sessions.Values.Where(s => Store.Find(s.Peer.Fingerprint)?.DeviceId != s.Peer.DeviceId).ToArray()) stale.Close();
                        PairingChanged?.Invoke();
                    }
                    finally { pairingSessionGate.Release(); }
                }
                else if (alpn == Session.Alpn)
                {
                    var peer = Store.Find(fingerprint) ?? throw new AuthenticationFailure("Unpaired fingerprint.");
                    if (expectedPeer is Guid expected && peer.DeviceId != expected) throw new AuthenticationFailure("Discovered peer identity mismatch.");
                    using var session = new Session(this, ssl, peer, initiator, ct);
                    try { await session.Run(timing.HandshakeHello - System.Diagnostics.Stopwatch.GetElapsedTime(connectedAt)); }
                    finally
                    {
                        bool closedActive = session.Registered;
                        lock (sessionGate) { if (sessions.GetValueOrDefault(fingerprint) == session) { sessions.Remove(fingerprint); closedActive = true; } }
                        if (closedActive) SessionClosed?.Invoke(peer.DeviceId);
                    }
                }
                else throw new AuthenticationFailure("ALPN rejected.");
            }
            catch (Exception) when (!initiator)
            {
                if (pairingSession) { pairing.Fail(); PairingChanged?.Invoke(); }
                Diagnostic?.Invoke(pairingSession ? "pair_failed" : "session_closed");
            }
        }
    }

    private bool ValidateCertificate(X509Certificate? certificate, bool initiator, string? requestedAlpn)
    {
        if (certificate is null) return false;
        try
        {
            using var cert = new X509Certificate2(certificate);
            string fp = DeviceIdentity.FingerprintOf(cert);
            if (fp == Identity.Fingerprint) return false;
            return initiator ? requestedAlpn == PairingSession.Alpn || Store.Find(fp) is not null : pairing.Active || Store.Find(fp) is not null;
        }
        catch (CryptographicException) { return false; }
        catch (AuthenticationFailure) { return false; }
    }

    internal static void ValidateCipher(SslStream ssl)
    {
        string suite = ssl.NegotiatedCipherSuite.ToString();
        bool allowed = ssl.SslProtocol == SslProtocols.Tls13
            ? suite is "TLS_AES_128_GCM_SHA256" or "TLS_AES_256_GCM_SHA384" or "TLS_CHACHA20_POLY1305_SHA256"
            : ssl.SslProtocol == SslProtocols.Tls12 && suite.StartsWith("TLS_ECDHE_", StringComparison.Ordinal) &&
              (suite.Contains("_GCM_", StringComparison.Ordinal) || suite.Contains("_CHACHA20_POLY1305_", StringComparison.Ordinal));
        if (!allowed) throw new AuthenticationFailure("TLS cipher rejected.");
    }

    private bool Register(Session candidate)
    {
        lock (sessionGate)
        {
            if (Store.Find(candidate.Peer.Fingerprint)?.DeviceId != candidate.Peer.DeviceId) return false;
            if (sessions.TryGetValue(candidate.Peer.Fingerprint, out var existing))
            {
                // Apply fingerprint tie-breaking only to simultaneous opposite-direction dials;
                // a newer authenticated connection in the same direction replaces a dead/stale socket.
                if (existing.Initiator != candidate.Initiator)
                {
                    bool preferInitiator = string.CompareOrdinal(Identity.Fingerprint, candidate.Peer.Fingerprint) < 0;
                    if (existing.Initiator == preferInitiator || candidate.Initiator != preferInitiator) return false;
                }
                existing.Close();
            }
            candidate.Registered = true;
            sessions[candidate.Peer.Fingerprint] = candidate;
            return true;
        }
    }

    internal void Notify(TextEventMessage message) => Received?.Invoke(new(message.OriginDeviceId, message.Sequence, message.EventId, message.ContentHash));
    internal void NotifySkipped(ImageEventMessage message) => ImageSkipped?.Invoke(new(message.OriginDeviceId, message.Sequence, message.EventId, message.ContentHash));
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); listeningPort = 0; listener?.Stop();
        lock (sessionGate) foreach (var session in sessions.Values.ToArray()) session.Close();
        // Accepted and initiated connections are drained before their identity/store is released.
        while (!workers.IsEmpty)
        {
            try { await Task.WhenAll(workers.Values); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            if (!workers.IsEmpty) await Task.Yield();
        }
        try { Identity.Dispose(); } finally { Store.Dispose(); lifetime.Dispose(); receiving.Dispose(); pairingSessionGate.Dispose(); }
    }

    private sealed class Session : IDisposable
    {
        public const string Alpn = "clipshelf-sync/1";
        public PairedDevice Peer { get; }
        public bool Initiator { get; }
        public bool Ready { get; private set; }
        public bool Registered { get; set; }
        private readonly TransportNode node;
        private readonly SslStream stream;
        private readonly CancellationTokenSource stop;
        private readonly SemaphoreSlim writing = new(1);
        private readonly SemaphoreSlim wake = new(0, 1);
        private string peerName;
        private ulong sentThrough;
        private ulong floorSentThrough;
        private bool peerImage, localImage;
        private int disposed;
        public Session(TransportNode node, SslStream stream, PairedDevice peer, bool initiator, CancellationToken ct)
        { this.node = node; this.stream = stream; Peer = peer; peerName = peer.DeviceName; Initiator = initiator; stop = CancellationTokenSource.CreateLinkedTokenSource(ct); }
        public void Wake() { if (wake.CurrentCount == 0) try { wake.Release(); } catch (SemaphoreFullException) { } }
        public void Close()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Cancel(); stream.Dispose();
        }
        public void Dispose()
        {
            Close(); stop.Dispose(); writing.Dispose(); wake.Dispose();
        }
        private async Task Write(ProtocolMessage message)
        {
            byte[] bytes = FrameCodec.Encode(ProtocolCodec.Encode(message));
            await writing.WaitAsync(stop.Token);
            try { await stream.WriteAsync(bytes, stop.Token); await stream.FlushAsync(stop.Token); }
            finally { writing.Release(); }
        }
        private async Task<object> Read() => TransportControl.Decode(await Wire.ReadAsync(stream, ProtocolConstants.MaxFrameBytes, stop.Token), localImage);
        private async Task WriteRaw(byte[] json)
        {
            byte[] prefix = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)json.Length);
            await stream.WriteAsync(prefix, stop.Token); await stream.WriteAsync(json, stop.Token);
        }
        private async Task WriteFloor(ulong floor)
        {
            await writing.WaitAsync(stop.Token);
            try { await Wire.WriteAsync(stream, TransportControl.Encode(node.Identity.DeviceId, floor), 4096, stop.Token); }
            finally { writing.Release(); }
            floorSentThrough = floor;
            sentThrough = Math.Max(sentThrough, floor);
        }
        // §2.3: the header and all chunks go out back to back; holding the write lock keeps
        // ACKs and other frames from this connection out of the middle of the transfer.
        private async Task WriteImage(ImageEventMessage header, byte[] png)
        {
            var current = header with { MessageId = Guid.NewGuid(), SentAtUtc = DateTimeOffset.UtcNow };
            await writing.WaitAsync(stop.Token);
            try
            {
                await WriteRaw(ImageCodec.Encode(current));
                for (int index = 0; index < header.ChunkCount; index++)
                    await WriteRaw(ImageCodec.Encode(Guid.NewGuid(), DateTimeOffset.UtcNow, header.EventId, index, ImageCodec.Chunk(png, index).Span));
                await stream.FlushAsync(stop.Token);
            }
            finally { writing.Release(); }
        }
        // §2.3/§2.4: everything after the header must be its chunks; then hash and full decode.
        private async Task<byte[]> ReceiveImage(ImageEventMessage header)
        {
            using var assembler = new ImageAssembler(header, node.Store.IncomingDirectory);
            while (!assembler.Complete)
            {
                object frame;
                try { frame = await Read().WaitAsync(node.ImageChunkTimeout, stop.Token); }
                catch (TimeoutException) { throw ImageCodec.Invalid("Next image chunk did not arrive within the timeout."); }
                assembler.Add(frame);
            }
            byte[] png = assembler.Finish();
            var (width, height) = await node.DecodeImage(png, stop.Token);
            if (width != header.Width || height != header.Height) throw ImageCodec.Invalid("Decoded image size differs from the header.");
            return png;
        }
        public async Task Run(TimeSpan helloRemaining)
        {
            Task? sender = null;
            try
            {
                using (var helloDeadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                {
                    helloDeadline.CancelAfter(helloRemaining > TimeSpan.Zero ? helloRemaining : TimeSpan.Zero);
                    localImage = node.ImageSyncEnabled;
                    await Write(new HelloMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, node.Identity.DeviceId, node.DeviceName, "transport-1", [1],
                        localImage ? ["text", ImageCodec.Capability] : ["text"])).WaitAsync(helloDeadline.Token);
                    object first = await Read().WaitAsync(helloDeadline.Token);
                    if (first is not HelloMessage hello || hello.DeviceId != Peer.DeviceId)
                        throw new ProtocolException("invalid_device_id", "Hello identity mismatch.");
                    node.PeerAuthenticated?.Invoke(Peer.DeviceId);
                    if (!node.Register(this)) return;
                    peerName = hello.DeviceName;
                    peerImage = hello.Capabilities.Contains(ImageCodec.Capability, StringComparer.Ordinal);
                    node.Store.UpdatePeerName(Peer.DeviceId, peerName);
                    helloDeadline.CancelAfter(node.timing.HandshakeHello);
                    await Write(new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Peer.DeviceId, node.Store.Inbound(Peer.DeviceId)));
                    if (await Read().WaitAsync(helloDeadline.Token) is not AckMessage initial)
                        throw new ProtocolException("invalid_message", "Initial ACK required.");
                    node.Store.Acknowledge(Peer.DeviceId, initial);
                    sentThrough = initial.AcceptedThroughSequence;
                    Ready = true;
                    node.SessionReady?.Invoke(Peer.DeviceId, stream.SslProtocol.ToString(), stream.NegotiatedCipherSuite.ToString());
                }
                sender = SendLoop();
                while (true)
                {
                    switch (await Read())
                    {
                        case SequenceFloor floor:
                            if (floor.OriginDeviceId != Peer.DeviceId) throw new AuthenticationFailure("Floor origin mismatch.");
                            bool floorAdvanced;
                            await node.receiving.WaitAsync(stop.Token);
                            try
                            {
                                if (node.Store.Find(Peer.Fingerprint)?.DeviceId != Peer.DeviceId) throw new AuthenticationFailure("Device removed.");
                                floorAdvanced = node.Store.AdvanceFloor(floor.OriginDeviceId, floor.Floor);
                            }
                            finally { node.receiving.Release(); }
                            if (floorAdvanced)
                                await Write(new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Peer.DeviceId, node.Store.Inbound(Peer.DeviceId)));
                            break;
                        case TextEventMessage text:
                            if (text.OriginDeviceId != Peer.DeviceId) throw new ProtocolException("invalid_device_id", "Origin mismatch.");
                            bool imported;
                            await node.receiving.WaitAsync(stop.Token);
                            try
                            {
                                if (node.Store.Find(Peer.Fingerprint)?.DeviceId != Peer.DeviceId) throw new AuthenticationFailure("Device removed.");
                                imported = node.Store.ShouldImport(text);
                                if (imported && node.ImportTextAsync is { } import)
                                    await import(new(text.OriginDeviceId, peerName, text.Sequence, text.EventId, text.ContentHash, text.Text, text.CapturedAtUtc), stop.Token);
                                if (imported) node.Store.Receive(text);
                            }
                            finally { node.receiving.Release(); }
                            await Write(new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Peer.DeviceId, node.Store.Inbound(Peer.DeviceId)));
                            if (imported) node.Notify(text);
                            break;
                        case ImageEventMessage image:
                            // §1: a local Hello without "image" means any image frame is unsupported.
                            if (!localImage) throw new ProtocolException("unsupported_message_type", "Image sync is not enabled on this device.");
                            if (image.OriginDeviceId != Peer.DeviceId) throw new ProtocolException("invalid_device_id", "Origin mismatch.");
                            byte[] png = await ReceiveImage(image);
                            bool importedImage;
                            await node.receiving.WaitAsync(stop.Token);
                            try
                            {
                                if (node.Store.Find(Peer.Fingerprint)?.DeviceId != Peer.DeviceId) throw new AuthenticationFailure("Device removed.");
                                importedImage = node.Store.ShouldImport(image.SequenceKey);
                                if (importedImage && node.ImportImageAsync is { } importImage)
                                    await importImage(new(image.OriginDeviceId, peerName, image.Sequence, image.EventId, image.ContentHash, png, image.Width, image.Height, image.CapturedAtUtc), stop.Token);
                                if (importedImage) node.Store.Receive(image.SequenceKey);
                            }
                            finally { node.receiving.Release(); }
                            await Write(new AckMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, Peer.DeviceId, node.Store.Inbound(Peer.DeviceId)));
                            if (importedImage) node.Notify(image.SequenceKey);
                            break;
                        case ImageChunkMessage:
                            if (!localImage) throw new ProtocolException("unsupported_message_type", "Image sync is not enabled on this device.");
                            throw ImageCodec.Invalid("Image chunk without an image event.");
                        case AckMessage ack: node.Store.Acknowledge(Peer.DeviceId, ack); break;
                        case ErrorMessage: throw new AuthenticationFailure("Peer reported a protocol error.");
                        default: throw new ProtocolException("invalid_message", "Unexpected session message.");
                    }
                }
            }
            catch (ProtocolException e)
            {
                try { await Write(new ErrorMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, e.Code, null, null)); } catch (IOException) { }
                throw;
            }
            finally
            {
                stop.Cancel();
                if (sender is not null) try { await sender; } catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }

            }
        }
        private async Task SendLoop()
        {
            try
            {
                while (true)
                {
                    var batch = node.Store.Outbox(sentThrough, node.Store.Outbound(Peer.DeviceId), floorSentThrough, Peer.DeviceId);
                    if (batch.Floor is ulong floor)
                    {
                        await writing.WaitAsync(stop.Token);
                        try { await Wire.WriteAsync(stream, TransportControl.Encode(node.Identity.DeviceId, floor), 4096, stop.Token); }
                        finally { writing.Release(); }
                        floorSentThrough = floor;
                        sentThrough = Math.Max(sentThrough, floor);
                    }
                    ulong? skipped = null;
                    foreach (byte[] bytes in batch.Events)
                    {
                        object pending = StateStore.DecodeEvent(bytes);
                        if (node.Store.Find(Peer.Fingerprint)?.DeviceId != Peer.DeviceId) throw new AuthenticationFailure("Device removed or re-paired.");
                        if (pending is ImageEventMessage image)
                        {
                            // §3: a peer without "image" (or a lost outbox file) gets a sequence-floor instead,
                            // merged across consecutive images and sent before the next event.
                            byte[]? png = peerImage && !node.Store.IsSkipped(Peer.DeviceId, image.Sequence) ? node.Store.ReadOutboxImage(image.EventId) : null;
                            if (png is null || png.Length != image.ByteLength)
                            {
                                // draft-2 §3: record the skip for this peer before the floor is sent.
                                if (!node.Store.IsSkipped(Peer.DeviceId, image.Sequence)) { node.Store.MarkSkipped(Peer.DeviceId, image.Sequence); node.NotifySkipped(image); }
                                skipped = image.Sequence; continue;
                            }
                            if (skipped is ulong floorBefore) { await WriteFloor(floorBefore); skipped = null; }
                            await WriteImage(image, png); sentThrough = image.Sequence;
                            continue;
                        }
                        if (skipped is ulong floorBeforeText) { await WriteFloor(floorBeforeText); skipped = null; }
                        var message = (TextEventMessage)pending;
                        await Write(message); sentThrough = message.Sequence;
                    }
                    if (skipped is ulong trailing) await WriteFloor(trailing);
                    await wake.WaitAsync(TimeSpan.FromSeconds(30), stop.Token);
                }
            }
            catch { stop.Cancel(); throw; }
        }
    }
}
