using System.Text.Json;
using SyncProtocolContract;

namespace ClipShelf.SyncTransport;

public sealed record PairedDevice(Guid DeviceId, string DeviceName, string Fingerprint, DateTimeOffset PairedAtUtc);
public sealed record PeerEndpoint(string Host, int Port);
public sealed record IncomingText(Guid OriginDeviceId, string DeviceName, ulong Sequence, Guid EventId, string ContentHash, string Text, DateTimeOffset CapturedAtUtc);
public sealed record ReceivedEvent(Guid OriginDeviceId, ulong Sequence, Guid EventId, string ContentHash);

internal sealed class StoredState
{
    public int Version { get; set; } = 1;
    public Guid DeviceId { get; set; } = Guid.NewGuid();
    public ulong NextSequence { get; set; } = 1;
    public ulong DroppedThrough { get; set; }
    public List<PairedDevice> PairedDevices { get; set; } = [];
    public Dictionary<Guid, ulong> InboundWatermarks { get; set; } = [];
    public Dictionary<Guid, ulong> PairingFloors { get; set; } = [];
    public Dictionary<Guid, ulong> OutboundWatermarks { get; set; } = [];
    public Dictionary<Guid, PeerEndpoint> LastEndpoints { get; set; } = [];
    public List<byte[]> PendingEvents { get; set; } = [];
    // Retained with receive timestamps independent of untrusted capturedAtUtc.
    public Dictionary<Guid, DateTimeOffset> QueuedAtUtc { get; set; } = [];
    public List<SequenceRecord> SeenEvents { get; set; } = [];
    // draft-2 §3: per peer, image sequences already skipped with a sequence-floor; never sent to that peer later.
    public Dictionary<Guid, List<ulong>> SkippedImages { get; set; } = [];
    public bool IdentityInitialized { get; set; }
}

internal sealed class StateStore : IDisposable
{
    internal const long MaxStateBytes = 1L << 30;
    internal const int MaxSeenEvents = 4096;
    internal const long MaxPendingImageBytes = 256L << 20;
    private readonly object gate = new();
    private readonly string path;
    // Outbound image bytes live beside the state, named by eventId; the state keeps only the header.
    internal string OutboxDirectory { get; }
    internal string IncomingDirectory { get; }
    private readonly FileStream lease;
    private StoredState state;
    private bool disposed;
    private SequenceState sequences = new();
    internal Action? BeforeReplaceForTest { get; set; }

    public StateStore(string directory)
    {
        Directory.CreateDirectory(directory);
        lease = new FileStream(Path.Combine(directory, "transport.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        path = Path.Combine(directory, "sync-state.json");
        OutboxDirectory = Path.Combine(directory, "outbox");
        IncomingDirectory = Path.Combine(directory, "incoming");
        try
        {
            // Partial receives never survive a restart.
            if (Directory.Exists(IncomingDirectory)) foreach (var stale in Directory.EnumerateFiles(IncomingDirectory, "*.part")) TryDelete(stale);
            if (File.Exists(path) && new FileInfo(path).Length > MaxStateBytes) throw new InvalidDataException("State size limit exceeded.");
            if (File.Exists(path))
            {
                using var input = File.OpenRead(path);
                state = JsonSerializer.Deserialize<StoredState>(input) ?? throw new InvalidDataException("Empty state.");
            }
            else state = new();
            if (state.Version != 1 || state.DeviceId == Guid.Empty || state.NextSequence == 0) throw new InvalidDataException("Invalid state.");
            Rebuild();
            Prune(DateTimeOffset.UtcNow);
            Save();
            SweepOutbox();
        }
        catch { lease.Dispose(); throw; }
    }

    public bool IdentityInitialized { get { lock (gate) return state.IdentityInitialized; } }
    public void MarkIdentityInitialized() => Change(() => state.IdentityInitialized = true);

    public Guid DeviceId { get { lock (gate) return state.DeviceId; } }
    public IReadOnlyList<PairedDevice> Peers { get { lock (gate) return state.PairedDevices.ToArray(); } }
    public IReadOnlyDictionary<Guid, PeerEndpoint> Endpoints { get { lock (gate) return new Dictionary<Guid, PeerEndpoint>(state.LastEndpoints); } }
    public void UpdatePeerName(Guid peer, string name) => Change(() =>
    {
        int index = state.PairedDevices.FindIndex(p => p.DeviceId == peer);
        if (index < 0) throw new AuthenticationFailure("Device removed.");
        if (state.PairedDevices[index].DeviceName != name) state.PairedDevices[index] = state.PairedDevices[index] with { DeviceName = name };
        return true;
    });
    public void RememberEndpoint(Guid peer, string host, int port) => Change(() =>
    {
        if (state.PairedDevices.All(p => p.DeviceId != peer)) return false;
        state.LastEndpoints[peer] = new(host, port); return true;
    });
    public PairedDevice? Find(string fingerprint) { lock (gate) return state.PairedDevices.SingleOrDefault(p => p.Fingerprint == fingerprint); }
    public ulong Inbound(Guid id) { lock (gate) return sequences.GetWatermark(id); }
    public ulong Outbound(Guid id) { lock (gate) return state.OutboundWatermarks.GetValueOrDefault(id); }

    private void Rebuild()
    {
        if (state.PairedDevices.Count > 64) throw new InvalidDataException("Peer capacity exceeded.");
        // Older draft-2 stores could retain 8192 entries; discard only acknowledged
        // metadata during migration, never unresolved gaps.
        while (state.SeenEvents.Count > MaxSeenEvents)
        {
            int i = state.SeenEvents.FindIndex(r => r.Sequence <= state.InboundWatermarks.GetValueOrDefault(r.OriginDeviceId));
            if (i < 0) throw new InvalidDataException("Metadata capacity exceeded by unresolved gaps.");
            state.SeenEvents.RemoveAt(i);
        }
        sequences = new(state.InboundWatermarks, state.SeenEvents);
        foreach (var item in state.InboundWatermarks)
            if (sequences.GetWatermark(item.Key) != item.Value) throw new InvalidDataException("Watermark mismatch.");
        foreach (var bytes in state.PendingEvents)
        {
            var e = Meta(bytes);
            if (e.Origin != state.DeviceId || e.Sequence >= state.NextSequence) throw new InvalidDataException("Invalid outbox.");
        }
    }

    // Pending events are encoded textEvent messages or imageEvent headers; both share one sequence stream.
    internal static (Guid Origin, ulong Sequence, Guid EventId, ImageEventMessage? Image) Meta(byte[] bytes)
    {
        if (ImageCodec.IsImageType(bytes, out _) && ImageCodec.Decode(bytes) is ImageEventMessage image)
            return (image.OriginDeviceId, image.Sequence, image.EventId, image);
        var text = (TextEventMessage)ProtocolCodec.Decode(bytes);
        return (text.OriginDeviceId, text.Sequence, text.EventId, null);
    }
    internal static object DecodeEvent(byte[] bytes) => Meta(bytes).Image is { } image ? image : ProtocolCodec.Decode(bytes);
    private string OutboxPath(Guid eventId) => Path.Combine(OutboxDirectory, eventId.ToString("N") + ".png");
    public byte[]? ReadOutboxImage(Guid eventId)
    {
        try { return File.ReadAllBytes(OutboxPath(eventId)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    // Image files written but whose header is not committed yet; the sweep must not take them.
    private readonly HashSet<Guid> reserved = [];
    private static void TryDelete(string file) { try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    // Deletes image files whose event was confirmed by every peer or dropped.
    private void SweepOutbox()
    {
        if (!Directory.Exists(OutboxDirectory)) return;
        HashSet<string> keep;
        lock (gate) keep = state.PendingEvents.Select(Meta).Where(m => m.Image is not null).Select(m => m.EventId).Concat(reserved)
            .Select(id => id.ToString("N") + ".png").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(OutboxDirectory))
            if (!keep.Contains(Path.GetFileName(file)) && !file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) TryDelete(file);
    }

    // §7: the bytes are written before the header is committed, so a committed header always has its file.
    public ReceivedEvent QueueImage(byte[] png, int width, int height, bool requirePeer = false)
    {
        if (!ImageCodec.WithinLimits(png.Length, width, height)) throw new ArgumentException("Image is outside the sync limits.");
        Guid eventId = Guid.NewGuid();
        Directory.CreateDirectory(OutboxDirectory);
        string file = OutboxPath(eventId), temp = file + ".tmp";
        lock (gate) reserved.Add(eventId);
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough)) { stream.Write(png); stream.Flush(true); }
            File.Move(temp, file, true);
            return Change(() =>
            {
                if (requirePeer && state.PairedDevices.Count == 0) throw new InvalidOperationException("No paired recipient.");
                if (state.NextSequence == ulong.MaxValue) throw new InvalidOperationException("Sequence exhausted.");
                var now = DateTimeOffset.UtcNow;
                var message = new ImageEventMessage(Guid.NewGuid(), now, eventId, state.DeviceId, state.NextSequence, now, ImageCodec.Hash(png),
                    png.Length, ImageCodec.ChunkCount(png.Length), width, height);
                state.NextSequence++;
                state.PendingEvents.Add(ImageCodec.Encode(message)); state.QueuedAtUtc.Add(eventId, now);
                Prune(now);
                return new ReceivedEvent(message.OriginDeviceId, message.Sequence, message.EventId, message.ContentHash);
            });
        }
        catch { TryDelete(temp); TryDelete(file); throw; }
        finally { TryDelete(temp); lock (gate) reserved.Remove(eventId); }
    }

    public bool IsSkipped(Guid peer, ulong sequence) { lock (gate) return state.SkippedImages.TryGetValue(peer, out var list) && list.Contains(sequence); }
    // Persisted before the floor goes out. A floor is not an ACK: OutboundWatermarks moves only on the peer's ack.
    public void MarkSkipped(Guid peer, ulong sequence) => Change(() =>
    {
        if (state.PairedDevices.All(p => p.DeviceId != peer)) return false;
        if (!state.SkippedImages.TryGetValue(peer, out var list)) state.SkippedImages[peer] = list = [];
        if (!list.Contains(sequence)) list.Add(sequence);
        return true;
    });

    private T Change<T>(Func<T> change)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // Encoded events are immutable and never exposed without copying. Snapshot
            // collections, not base64-serialize the entire (potentially large) outbox.
            StoredState previous = Snapshot(state);
            T result;
            try { result = change(); Save(); }
            catch { state = previous; Rebuild(); throw; }
            SweepOutbox();
            return result;
        }
    }

    private static StoredState Snapshot(StoredState source) => new()
    {
        Version = source.Version, DeviceId = source.DeviceId, NextSequence = source.NextSequence,
        DroppedThrough = source.DroppedThrough, IdentityInitialized = source.IdentityInitialized,
        PairedDevices = new(source.PairedDevices), InboundWatermarks = new(source.InboundWatermarks),
        PairingFloors = new(source.PairingFloors), OutboundWatermarks = new(source.OutboundWatermarks),
        LastEndpoints = new(source.LastEndpoints), PendingEvents = new(source.PendingEvents),
        QueuedAtUtc = new(source.QueuedAtUtc), SeenEvents = new(source.SeenEvents),
        SkippedImages = source.SkippedImages.ToDictionary(e => e.Key, e => new List<ulong>(e.Value))
    };

    private void Save()
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, state); stream.Flush(true); }
            if (new FileInfo(temp).Length > MaxStateBytes) throw new InvalidDataException("State size limit exceeded.");
            BeforeReplaceForTest?.Invoke();
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void ValidatePair(Guid id, string fingerprint)
    {
        lock (gate)
        {
            if (state.PairedDevices.All(p => p.DeviceId != id) && state.PairedDevices.Count >= 64)
                throw new AuthenticationFailure("Paired device limit reached.");
            if (state.PairedDevices.Any(p => p.DeviceId != id && p.Fingerprint == fingerprint))
                throw new AuthenticationFailure("Fingerprint already belongs to another device.");
        }
    }

    public void Pair(PairedDevice peer) => Change(() =>
    {
        ValidatePair(peer.DeviceId, peer.Fingerprint);
        if (state.PairedDevices.Any(p => p.DeviceId != peer.DeviceId && p.Fingerprint == peer.Fingerprint))
            throw new AuthenticationFailure("Fingerprint already belongs to another device.");
        state.PairedDevices.RemoveAll(p => p.DeviceId == peer.DeviceId);
        state.PairedDevices.Add(peer);
        state.PairingFloors[peer.DeviceId] = state.NextSequence - 1;
        return true;
    });

    public ReceivedEvent Queue(string text, bool requirePeer = false) => Change(() =>
    {
        if (requirePeer && state.PairedDevices.Count == 0) throw new InvalidOperationException("No paired recipient.");
        var now = DateTimeOffset.UtcNow;
        if (state.NextSequence == ulong.MaxValue) throw new InvalidOperationException("Sequence exhausted.");
        var message = new TextEventMessage(Guid.NewGuid(), now, Guid.NewGuid(), state.DeviceId, state.NextSequence, now, ContentHash.Compute(text), text);
        byte[] encoded = ProtocolCodec.Encode(message);
        _ = FrameCodec.Encode(encoded);
        state.NextSequence++;
        state.PendingEvents.Add(encoded); state.QueuedAtUtc.Add(message.EventId, now);
        Prune(now);
        return new ReceivedEvent(message.OriginDeviceId, message.Sequence, message.EventId, message.ContentHash);
    });

    private bool Prune(DateTimeOffset now)
    {
        bool changed = false;
        foreach (byte[] bytes in state.PendingEvents.ToArray())
        {
            var message = Meta(bytes);
            if (state.QueuedAtUtc[message.EventId] < now.AddDays(-7))
            {
                state.DroppedThrough = Math.Max(state.DroppedThrough, message.Sequence);
                state.PendingEvents.Remove(bytes);
                changed = true;
            }
        }
        if (state.PendingEvents.Count > 500)
        {
            int count = state.PendingEvents.Count - 500;
            state.DroppedThrough = Math.Max(state.DroppedThrough, Meta(state.PendingEvents[count - 1]).Sequence);
            state.PendingEvents.RemoveRange(0, count);
            changed = true;
        }
        // §7: pending image bytes are capped; the oldest events (text or image) are dropped first.
        long imageBytes = state.PendingEvents.Sum(b => (long)(Meta(b).Image?.ByteLength ?? 0));
        while (imageBytes > MaxPendingImageBytes && state.PendingEvents.Count > 0)
        {
            var oldest = Meta(state.PendingEvents[0]);
            imageBytes -= oldest.Image?.ByteLength ?? 0;
            state.DroppedThrough = Math.Max(state.DroppedThrough, oldest.Sequence);
            state.PendingEvents.RemoveAt(0);
            changed = true;
        }
        var retained = state.PendingEvents.Select(b => Meta(b).EventId).ToHashSet();
        foreach (Guid id in state.QueuedAtUtc.Keys.Where(id => !retained.Contains(id)).ToArray()) { state.QueuedAtUtc.Remove(id); changed = true; }
        return changed;
    }

    public byte[][] Pending(ulong after) => Change(() =>
    {
        Prune(DateTimeOffset.UtcNow);
        return state.PendingEvents.Where(b => Meta(b).Sequence > after).Select(b => b.ToArray()).ToArray();
    });

    public void Acknowledge(Guid peer, AckMessage ack) => Change(() =>
    {
        if (ack.OriginDeviceId != state.DeviceId || ack.AcceptedThroughSequence >= state.NextSequence)
            throw new ProtocolException("sequence_conflict", "Invalid ACK origin or watermark.");
        if (state.PairedDevices.Count > 0 && state.PairedDevices.All(p => p.DeviceId != peer)) return false;
        state.OutboundWatermarks[peer] = Math.Max(state.OutboundWatermarks.GetValueOrDefault(peer), ack.AcceptedThroughSequence);
        // Skips at or below the acknowledged watermark can never be resent anyway.
        if (state.SkippedImages.TryGetValue(peer, out var skipped))
        {
            skipped.RemoveAll(s => s <= state.OutboundWatermarks[peer]);
            if (skipped.Count == 0) state.SkippedImages.Remove(peer);
        }
        PruneConfirmed();
        return true;
    });

    private bool IsEvictedReplay(TextEventMessage message) =>
        message.Sequence <= sequences.GetWatermark(message.OriginDeviceId) &&
        !state.SeenEvents.Any(r => r.OriginDeviceId == message.OriginDeviceId && (r.EventId == message.EventId || r.Sequence == message.Sequence));

    public bool ShouldImport(TextEventMessage message)
    {
        lock (gate)
        {
            if (IsEvictedReplay(message)) return false;
            var probe = new SequenceState(state.InboundWatermarks, state.SeenEvents);
            var result = probe.Accept(message);
            if (result.Imported && state.SeenEvents.Count >= MaxSeenEvents &&
                message.Sequence > probe.GetWatermark(message.OriginDeviceId) &&
                state.SeenEvents.All(r => r.Sequence > probe.GetWatermark(r.OriginDeviceId)))
                throw new ProtocolException("sequence_conflict", "Metadata capacity exhausted by unresolved gaps.");
            return result.Imported;
        }
    }

    public bool Receive(TextEventMessage message) => Change(() =>
    {
        if (IsEvictedReplay(message)) return false;
        var result = sequences.Accept(message);
        if (result.Imported) state.SeenEvents.Add(new(message.OriginDeviceId, message.Sequence, message.EventId, message.ContentHash));
        state.InboundWatermarks[message.OriginDeviceId] = result.AcceptedThroughSequence;
        BoundMetadata();
        return result.Imported;
    });

    private void BoundMetadata()
    {
        while (state.SeenEvents.Count > MaxSeenEvents)
        {
            int index = state.SeenEvents.FindIndex(r => r.Sequence <= state.InboundWatermarks.GetValueOrDefault(r.OriginDeviceId));
            if (index < 0) throw new ProtocolException("sequence_conflict", "Too many unresolved gaps.");
            state.SeenEvents.RemoveAt(index);
        }
        sequences = new(state.InboundWatermarks, state.SeenEvents);
    }

    public bool AdvanceFloor(Guid origin, ulong floor) => Change(() =>
    {
        if (floor <= sequences.GetWatermark(origin)) return false;
        state.InboundWatermarks[origin] = floor;
        sequences = new(state.InboundWatermarks, state.SeenEvents);
        state.InboundWatermarks[origin] = sequences.GetWatermark(origin);
        BoundMetadata();
        return true;
    });

    public (ulong? Floor, byte[][] Events) Outbox(ulong after, ulong acknowledged = 0, ulong floorSentThrough = 0, Guid? peer = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var now = DateTimeOffset.UtcNow;
            StoredState? backup = null;
            if (state.PendingEvents.Count > 0)
            {
                backup = Snapshot(state);
                if (Prune(now))
                {
                    try { Save(); }
                    catch { state = backup; Rebuild(); throw; }
                    SweepOutbox();
                }
            }
            ulong start = Math.Max(after, peer.HasValue ? state.PairingFloors.GetValueOrDefault(peer.Value) : 0);
            byte[][] events = state.PendingEvents.Where(b => Meta(b).Sequence > start).Select(b => b.ToArray()).ToArray();
            ulong first = events.Length == 0 ? state.NextSequence : Meta(events[0]).Sequence;
            ulong candidate = first > 0 && first - 1 > after ? first - 1 : 0;
            if (state.DroppedThrough > acknowledged) candidate = Math.Max(candidate, state.DroppedThrough);
            ulong? floor = candidate > floorSentThrough ? candidate : null;
            return (floor, events);
        }
    }

    private void PruneConfirmed()
    {
        state.PendingEvents.RemoveAll(bytes =>
        {
            ulong sequence = Meta(bytes).Sequence;
            return state.PairedDevices.Count == 0 || state.PairedDevices.All(p =>
                sequence <= Math.Max(state.OutboundWatermarks.GetValueOrDefault(p.DeviceId), state.PairingFloors.GetValueOrDefault(p.DeviceId)));
        });
        Prune(DateTimeOffset.UtcNow);
    }

    public void RemovePeer(Guid id) => Change(() =>
    {
        state.PairedDevices.RemoveAll(p => p.DeviceId == id);
        state.PairingFloors.Remove(id); state.OutboundWatermarks.Remove(id); state.LastEndpoints.Remove(id); state.SkippedImages.Remove(id);
        state.InboundWatermarks.Remove(id); state.SeenEvents.RemoveAll(r => r.OriginDeviceId == id);
        sequences = new(state.InboundWatermarks, state.SeenEvents);
        PruneConfirmed(); return true;
    });

    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; lease.Dispose(); } }
}
