using System.Buffers.Binary;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace ClipShelf.SyncTransport;

internal static class Wire
{
    public static async Task WriteAsync(Stream stream, byte[] body, int limit, CancellationToken ct)
    {
        if (body.Length is < 1 || body.Length > limit) throw new InvalidDataException("Frame length rejected.");
        byte[] prefix = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)body.Length);
        await stream.WriteAsync(prefix, ct); await stream.WriteAsync(body, ct); await stream.FlushAsync(ct);
    }

    public static async Task<byte[]> ReadAsync(Stream stream, int limit, CancellationToken ct)
    {
        byte[] prefix = new byte[4]; await stream.ReadExactlyAsync(prefix, ct);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length is < 1 || length > limit) throw new InvalidDataException("Frame length rejected.");
        byte[] body = new byte[(int)length]; await stream.ReadExactlyAsync(body, ct); return body;
    }
}

public sealed record PairingPrompt(string Code, Guid PeerDeviceId, string PeerName, string PeerFingerprint);
public delegate Task<bool> ConfirmPairing(PairingPrompt prompt, CancellationToken cancellationToken);

internal sealed class PairingWindow
{
    private readonly object gate = new();
    private long until;
    private int failures;
    public void Open() { lock (gate) { failures = 0; until = Environment.TickCount64 + 300_000; } }
    public void Close() { lock (gate) until = 0; }
    public bool Active { get { lock (gate) return failures < 3 && Environment.TickCount64 < until; } }
    public TimeSpan Remaining { get { lock(gate) return failures < 3 ? TimeSpan.FromMilliseconds(Math.Max(0,until-Environment.TickCount64)) : TimeSpan.Zero; } }
    public void Fail() { lock (gate) failures++; }
}

internal static class PairingSession
{
    internal const string Alpn = "clipshelf-pair/1";
    internal static async Task RunAsync(SslStream stream, DeviceIdentity local, string name, string remoteFingerprint,
        bool initiator, StateStore store, ConfirmPairing confirm, CancellationToken ct, TransportTiming timing)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timing.PairExchange);
        ct = deadline.Token;
        byte[] nonce = RandomNumberGenerator.GetBytes(32);
        byte[]? remoteNonce = null;
        try
        {
            Guid peerId; string peerName;
            string commitment;
            if (initiator)
            {
                await Send(new { type = "pair-commit", pairingVersion = 1, deviceId = local.DeviceId.ToString("D"), deviceName = name, commitment = PairingMath.Commitment(nonce) });
                var response = await Read("pair-nonce");
                (peerId, peerName) = Identity(response);
                remoteNonce = PairingMath.ParseHex(Required(response, "nonce"));
                await Send(new { type = "pair-reveal", nonce = PairingMath.Hex(nonce) });
            }
            else
            {
                var request = await Read("pair-commit");
                (peerId, peerName) = Identity(request);
                commitment = Required(request, "commitment");
                _ = PairingMath.ParseHex(commitment);
                await Send(new { type = "pair-nonce", pairingVersion = 1, deviceId = local.DeviceId.ToString("D"), deviceName = name, nonce = PairingMath.Hex(nonce) });
                var reveal = await Read("pair-reveal");
                remoteNonce = PairingMath.ParseHex(Required(reveal, "nonce"));
                if (!CryptographicOperations.FixedTimeEquals(PairingMath.ParseHex(commitment), SHA256.HashData(remoteNonce)))
                    throw new AuthenticationFailure("Commitment mismatch.");
            }
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            store.ValidatePair(peerId, remoteFingerprint);
            var (_, code) = initiator
                ? PairingMath.Compute(local.Fingerprint, remoteFingerprint, local.DeviceId, peerId, nonce, remoteNonce)
                : PairingMath.Compute(remoteFingerprint, local.Fingerprint, peerId, local.DeviceId, remoteNonce, nonce);
            using var confirmation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            confirmation.CancelAfter(timing.PairConfirmation);
            // User decision and remote decision run concurrently; a peer abort cancels the prompt.
            Task localDecision = ConfirmLocal();
            Task remoteDecision = ConfirmRemote();
            Task first = await Task.WhenAny(localDecision, remoteDecision);
            try { await first; await Task.WhenAll(localDecision, remoteDecision); }
            catch
            {
                confirmation.Cancel();
                try { await Task.WhenAll(localDecision, remoteDecision); } catch { }
                throw;
            }
            store.Pair(new(peerId, peerName, remoteFingerprint, DateTimeOffset.UtcNow));

            async Task ConfirmLocal()
            {
                bool accepted = await confirm(new(code, peerId, peerName, remoteFingerprint), confirmation.Token).WaitAsync(confirmation.Token);
                if (!accepted) throw new AuthenticationFailure("Pairing rejected.");
                await Send(new { type = "pair-confirm" });
            }
            async Task ConfirmRemote()
            {
                _ = await Read("pair-confirm", confirmation.Token);
            }
        }
        catch
        {
            try
            {
                using var abortTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await Wire.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new { type = "pair-abort", reason = "pairing_failed" }), 4096, abortTimeout.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(nonce);
            if (remoteNonce is not null) CryptographicOperations.ZeroMemory(remoteNonce);
        }

        async Task Send(object value) => await Wire.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(value), 4096, ct);
        async Task<JsonObject> Read(string expected, CancellationToken? token = null)
        {
            byte[] bytes = await Wire.ReadAsync(stream, 4096, token ?? ct);
            string json = new UTF8Encoding(false, true).GetString(bytes);
            if (json.StartsWith('\uFEFF')) throw new AuthenticationFailure("BOM rejected.");
            JsonObject obj = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject ?? throw new AuthenticationFailure("Object required.");
            if (Required(obj, "type") != expected) throw new AuthenticationFailure("Pairing order rejected.");
            return obj;
        }
        (Guid, string) Identity(JsonObject obj)
        {
            if (obj["pairingVersion"]?.GetValue<int>() != 1) throw new AuthenticationFailure("Pairing version rejected.");
            string id = Required(obj, "deviceId");
            if (!Guid.TryParseExact(id, "D", out Guid parsed) || parsed == Guid.Empty || parsed == local.DeviceId || id != parsed.ToString("D"))
                throw new AuthenticationFailure("Pairing identity rejected.");
            string deviceName = Required(obj, "deviceName"); ValidateName(deviceName);
            return (parsed, deviceName);
        }
    }

    private static string Required(JsonObject obj, string key) => obj[key]?.GetValue<string>() ?? throw new AuthenticationFailure("Missing pairing field.");
    internal static void ValidateName(string name)
    {
        // EnumerateRunes alone would silently replace unpaired UTF-16 surrogates.
        _ = new UTF8Encoding(false, true).GetBytes(name);
        if (name.EnumerateRunes().Count() is < 1 or > 128) throw new AuthenticationFailure("Invalid device name.");
    }
}
