using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace SyncSecurityContract;

internal sealed class ContractException(string code, string message) : Exception(message)
{
    internal string Code { get; } = code;
}

internal abstract record WireBody;
internal sealed record PairingOfferBody(ushort SyncVersion, byte[] PairingId, Guid InitiatorId, string Role,
    byte[] IdentityKey, byte[] EphemeralKey, byte[] Nonce, uint ExpiresSeconds) : WireBody;
internal sealed record PairingResponseBody(ushort SyncVersion, byte[] PairingId, Guid InitiatorId, Guid ResponderId,
    string InitiatorRole, string ResponderRole, byte[] InitiatorIdentityKey, byte[] ResponderIdentityKey,
    byte[] InitiatorEphemeralKey, byte[] ResponderEphemeralKey, byte[] InitiatorNonce, byte[] ResponderNonce,
    byte[] ResponderSignature) : WireBody;
internal sealed record PairingConfirmationBody(byte[] PairingId, string ConfirmerRole, byte[] Signature,
    byte[] ConfirmationMac) : WireBody;
internal sealed record PairingCancelBody(byte[] PairingId, string CancellerRole) : WireBody;
internal sealed record SessionOfferBody(ushort SyncVersion, byte[] HandshakeId, Guid InitiatorId, Guid ResponderId,
    byte[] InitiatorIdentityKey, byte[] InitiatorEphemeralKey, byte[] InitiatorNonce, byte[] InitiatorSignature) : WireBody;
internal sealed record SessionResponseBody(ushort SyncVersion, byte[] HandshakeId, Guid InitiatorId, Guid ResponderId,
    byte[] InitiatorIdentityKey, byte[] ResponderIdentityKey, byte[] InitiatorEphemeralKey, byte[] ResponderEphemeralKey,
    byte[] InitiatorNonce, byte[] ResponderNonce, byte[] ResponderSignature) : WireBody;
internal sealed record SessionFinalizeBody(byte[] HandshakeId, byte[] InitiatorSignature) : WireBody;
internal sealed record SecureFrameBody(ushort SyncVersion, string InnerMessageType, byte[] SessionId, string Direction,
    ulong Counter, byte[] Ciphertext, byte[] Tag) : WireBody;
internal sealed record ErrorBody(string Code, Guid? RelatedMessageId, string Message) : WireBody;
internal sealed record WireEnvelope(ushort SecurityVersion, string MessageType, Guid MessageId, DateTimeOffset SentAtUtc, WireBody Body);

internal static class WireParser
{
    private static readonly HashSet<string> EnvelopeFields = ["securityProtocolVersion", "messageType", "messageId", "sentAtUtc", "body"];
    internal static readonly HashSet<string> ErrorCodes = [
        "invalid_message", "unsupported_security_version", "unsupported_sync_version", "unsupported_message_type", "downgrade_detected",
        "invalid_role", "invalid_device_id", "invalid_base64url", "invalid_length", "invalid_public_key", "invalid_signature",
        "transcript_mismatch", "invalid_state", "pairing_expired", "pairing_cancelled", "confirmation_mismatch", "duplicate_confirmation",
        "pairing_limit", "pairing_rate_limited", "unpaired_peer", "revoked_peer", "identity_key_changed", "invalid_session",
        "invalid_counter", "replay_detected", "counter_overflow", "authentication_failed", "invalid_key_material"
    ];

    internal static WireEnvelope Parse(JsonObject envelope)
    {
        ExactFields(envelope, EnvelopeFields, "invalid_message");
        ushort security = U16(envelope, "securityProtocolVersion");
        if (security != 1) throw Error(security < 1 ? "downgrade_detected" : "unsupported_security_version", "Unsupported security version.");
        string type = String(envelope, "messageType", 1, 64);
        Guid messageId = Uuid(envelope, "messageId");
        string timestamp = String(envelope, "sentAtUtc", 20, 32);
        if (!timestamp.EndsWith('Z') || !DateTimeOffset.TryParseExact(timestamp,
                ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"], CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset sentAt))
            throw Error("invalid_message", "Invalid UTC timestamp.");
        JsonObject body = envelope["body"] as JsonObject ?? throw Error("invalid_message", "Body must be an object.");
        WireBody parsed = type switch
        {
            "pairingOffer" => ParsePairingOffer(body),
            "pairingResponse" => ParsePairingResponse(body),
            "pairingConfirmation" => ParsePairingConfirmation(body),
            "pairingCancel" => ParsePairingCancel(body),
            "sessionOffer" => ParseSessionOffer(body),
            "sessionResponse" => ParseSessionResponse(body),
            "sessionFinalize" => ParseSessionFinalize(body),
            "secureFrame" => ParseSecureFrame(body),
            "error" => ParseError(body),
            _ => throw Error("unsupported_message_type", "Unsupported message type.")
        };
        return new WireEnvelope(security, type, messageId, sentAt, parsed);
    }

    private static PairingOfferBody ParsePairingOffer(JsonObject o)
    {
        ExactFields(o, ["syncProtocolVersion", "pairingId", "initiatorDeviceId", "role", "initiatorIdentityPublicKey", "initiatorEphemeralPublicKey", "initiatorNonce", "expiresInSeconds"], "invalid_message");
        return new PairingOfferBody(SyncVersion(o), Bytes(o, "pairingId", 16), Uuid(o, "initiatorDeviceId"), Role(o, "role", "initiator"),
            PublicKey(o, "initiatorIdentityPublicKey"), PublicKey(o, "initiatorEphemeralPublicKey"), Bytes(o, "initiatorNonce", 32),
            U32(o, "expiresInSeconds", 120, 120));
    }

    private static PairingResponseBody ParsePairingResponse(JsonObject o)
    {
        ExactFields(o, ["syncProtocolVersion", "pairingId", "initiatorDeviceId", "responderDeviceId", "initiatorRole", "responderRole", "initiatorIdentityPublicKey", "responderIdentityPublicKey", "initiatorEphemeralPublicKey", "responderEphemeralPublicKey", "initiatorNonce", "responderNonce", "responderSignature"], "invalid_message");
        return new PairingResponseBody(SyncVersion(o), Bytes(o, "pairingId", 16), Uuid(o, "initiatorDeviceId"), Uuid(o, "responderDeviceId"),
            Role(o, "initiatorRole", "initiator"), Role(o, "responderRole", "responder"), PublicKey(o, "initiatorIdentityPublicKey"),
            PublicKey(o, "responderIdentityPublicKey"), PublicKey(o, "initiatorEphemeralPublicKey"), PublicKey(o, "responderEphemeralPublicKey"),
            Bytes(o, "initiatorNonce", 32), Bytes(o, "responderNonce", 32), Bytes(o, "responderSignature", 64));
    }

    private static PairingConfirmationBody ParsePairingConfirmation(JsonObject o)
    {
        ExactFields(o, ["pairingId", "confirmerRole", "signature", "confirmationMac"], "invalid_message");
        return new PairingConfirmationBody(Bytes(o, "pairingId", 16), Role(o, "confirmerRole", null), Bytes(o, "signature", 64), Bytes(o, "confirmationMac", 32));
    }

    private static PairingCancelBody ParsePairingCancel(JsonObject o)
    {
        ExactFields(o, ["pairingId", "cancellerRole"], "invalid_message");
        return new PairingCancelBody(Bytes(o, "pairingId", 16), Role(o, "cancellerRole", null));
    }

    private static SessionOfferBody ParseSessionOffer(JsonObject o)
    {
        ExactFields(o, ["syncProtocolVersion", "sessionHandshakeId", "initiatorDeviceId", "responderDeviceId", "initiatorIdentityPublicKey", "initiatorEphemeralPublicKey", "initiatorNonce", "initiatorSignature"], "invalid_message");
        return new SessionOfferBody(SyncVersion(o), Bytes(o, "sessionHandshakeId", 16), Uuid(o, "initiatorDeviceId"), Uuid(o, "responderDeviceId"),
            PublicKey(o, "initiatorIdentityPublicKey"), PublicKey(o, "initiatorEphemeralPublicKey"), Bytes(o, "initiatorNonce", 32), Bytes(o, "initiatorSignature", 64));
    }

    private static SessionResponseBody ParseSessionResponse(JsonObject o)
    {
        ExactFields(o, ["syncProtocolVersion", "sessionHandshakeId", "initiatorDeviceId", "responderDeviceId", "initiatorIdentityPublicKey", "responderIdentityPublicKey", "initiatorEphemeralPublicKey", "responderEphemeralPublicKey", "initiatorNonce", "responderNonce", "responderSignature"], "invalid_message");
        return new SessionResponseBody(SyncVersion(o), Bytes(o, "sessionHandshakeId", 16), Uuid(o, "initiatorDeviceId"), Uuid(o, "responderDeviceId"),
            PublicKey(o, "initiatorIdentityPublicKey"), PublicKey(o, "responderIdentityPublicKey"), PublicKey(o, "initiatorEphemeralPublicKey"),
            PublicKey(o, "responderEphemeralPublicKey"), Bytes(o, "initiatorNonce", 32), Bytes(o, "responderNonce", 32), Bytes(o, "responderSignature", 64));
    }

    private static SessionFinalizeBody ParseSessionFinalize(JsonObject o)
    {
        ExactFields(o, ["sessionHandshakeId", "initiatorSignature"], "invalid_message");
        return new SessionFinalizeBody(Bytes(o, "sessionHandshakeId", 16), Bytes(o, "initiatorSignature", 64));
    }

    private static SecureFrameBody ParseSecureFrame(JsonObject o)
    {
        ExactFields(o, ["syncProtocolVersion", "innerMessageType", "sessionId", "direction", "counter", "ciphertext", "tag"], "invalid_message");
        string counterText = String(o, "counter", 1, 20);
        if (counterText.Length > 1 && counterText[0] == '0' || !ulong.TryParse(counterText, NumberStyles.None, CultureInfo.InvariantCulture, out ulong counter))
            throw Error("invalid_counter", "Counter is not canonical UInt64 decimal.");
        if (counter == 0) throw Error("replay_detected", "Counter zero is forbidden.");
        if (counter == ulong.MaxValue) throw Error("counter_overflow", "Counter exhausted.");
        string direction = String(o, "direction", 1, 32);
        if (direction is not ("initiatorToResponder" or "responderToInitiator")) throw Error("invalid_role", "Unknown direction.");
        return new SecureFrameBody(SyncVersion(o), String(o, "innerMessageType", 1, 64), Bytes(o, "sessionId", 16), direction, counter,
            BytesVariable(o, "ciphertext", 0, 1_200_000), Bytes(o, "tag", 16));
    }

    private static ErrorBody ParseError(JsonObject o)
    {
        HashSet<string> allowed = ["code", "relatedMessageId", "message"];
        if (o.Any(p => !allowed.Contains(p.Key)) || !o.ContainsKey("code") || !o.ContainsKey("message")) throw Error("invalid_message", "Invalid error body.");
        string code = String(o, "code", 1, 64);
        if (!ErrorCodes.Contains(code)) throw Error("invalid_message", "Unknown error code.");
        Guid? related = o.ContainsKey("relatedMessageId") ? Uuid(o, "relatedMessageId") : null;
        return new ErrorBody(code, related, String(o, "message", 1, 256));
    }

    private static ushort SyncVersion(JsonObject o) { ushort version = U16(o, "syncProtocolVersion"); if (version != 1) throw Error(version < 1 ? "downgrade_detected" : "unsupported_sync_version", "Unsupported sync version."); return version; }
    private static string Role(JsonObject o, string name, string? expected) { string value = String(o, name, 1, 16); if (value is not ("initiator" or "responder") || expected is not null && value != expected) throw Error("invalid_role", "Invalid role."); return value; }
    private static Guid Uuid(JsonObject o, string name)
    {
        string value = String(o, name, 36, 36);
        if (value != value.ToLowerInvariant() || !Guid.TryParseExact(value, "D", out Guid id) || id == Guid.Empty || value[14] != '4' || "89ab".IndexOf(value[19]) < 0)
            throw Error("invalid_device_id", "UUID must be canonical lowercase nonzero UUIDv4.");
        return id;
    }
    private static byte[] PublicKey(JsonObject o, string name)
    {
        byte[] value = Bytes(o, name, 65);
        try { using ECDsa key = ECDsa.Create(SecurityCrypto.PublicParameters(value)); _ = key.KeySize; }
        catch { throw Error("invalid_public_key", "Invalid P-256 public point."); }
        return value;
    }
    private static byte[] Bytes(JsonObject o, string name, int size) { byte[] value = BytesVariable(o, name, size, size); return value; }
    private static byte[] BytesVariable(JsonObject o, string name, int min, int max)
    {
        string text = String(o, name, 0, max * 2 + 8);
        if (text.Contains('=') || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw Error("invalid_base64url", "Binary field is not unpadded base64url.");
        byte[] value;
        try { value = SecurityCrypto.FromB64(text); } catch { throw Error("invalid_base64url", "Invalid base64url encoding."); }
        if (SecurityCrypto.B64(value) != text) throw Error("invalid_base64url", "Non-canonical base64url encoding.");
        if (value.Length < min || value.Length > max) throw Error("invalid_length", "Decoded binary length is invalid.");
        return value;
    }
    private static ushort U16(JsonObject o, string name)
    {
        JsonValue value = o[name] as JsonValue ?? throw Error("invalid_message", "Missing integer field.");
        if (!value.TryGetValue<int>(out int number) || number < 0 || number > ushort.MaxValue) throw Error("invalid_message", "Invalid UInt16.");
        return (ushort)number;
    }
    private static uint U32(JsonObject o, string name, uint min, uint max)
    {
        JsonValue value = o[name] as JsonValue ?? throw Error("invalid_message", "Missing integer field.");
        if (!value.TryGetValue<uint>(out uint number) || number < min || number > max) throw Error("invalid_message", "Invalid UInt32.");
        return number;
    }
    private static string String(JsonObject o, string name, int min, int max)
    {
        if (o[name] is not JsonValue value || !value.TryGetValue<string>(out string? text) || text is null || text.Length < min || text.Length > max)
            throw Error("invalid_message", "Missing or invalid string field: " + name);
        return text;
    }
    private static void ExactFields(JsonObject o, IEnumerable<string> fields, string code)
    {
        HashSet<string> expected = fields.ToHashSet(StringComparer.Ordinal);
        if (!o.Select(p => p.Key).ToHashSet(StringComparer.Ordinal).SetEquals(expected)) throw Error(code, "Missing or unexpected property.");
    }
    private static ContractException Error(string code, string message) => new(code, message);
}

internal enum PairingState { Idle, Offer, Response, AwaitingUserConfirmation, Confirmed, Cancelled, Expired, Failed }
internal enum SessionState { Idle, Offer, Response, Established, Failed }

internal sealed record TrustedPeer(Guid DeviceId, byte[] PinnedIdentityPublicKey, bool Revoked);
internal sealed record EndpointContext(string LocalRole, Guid LocalDeviceId, byte[] LocalIdentityPublicKey,
    bool LocalIdentityAvailable, TrustedPeer? TrustedPeer)
{
    internal static string RoleOf(JsonObject? setup)
    {
        string role = (setup?["endpoint"] as JsonObject)?["localRole"]?.GetValue<string>() ?? "responder";
        if (role is not ("initiator" or "responder")) throw new InvalidDataException("setup endpoint.localRole is invalid");
        return role;
    }

    internal static EndpointContext Parse(JsonObject? setup, LocalKeyProvider keys, Guid defaultInitiatorId, Guid defaultResponderId)
    {
        JsonObject? endpoint = setup?["endpoint"] as JsonObject;
        string role = RoleOf(setup);
        Guid defaultLocal = role == "initiator" ? defaultInitiatorId : defaultResponderId;
        Guid localId = ParseUuid(endpoint?["localDeviceId"]?.GetValue<string>() ?? defaultLocal.ToString("D"));
        byte[] localKey = keys.LocalIdentityPublicKey;
        bool localIdentityAvailable = endpoint?["localIdentityAvailable"]?.GetValue<bool>() ?? true;
        TrustedPeer? trust = null;
        if (endpoint?["trustedPeer"] is JsonObject peer)
        {
            Guid peerId = ParseUuid(peer["deviceId"]?.GetValue<string>() ?? throw new InvalidDataException("trustedPeer.deviceId missing"));
            byte[] pinned = SecurityCrypto.FromB64(peer["pinnedIdentityPublicKey"]?.GetValue<string>() ?? throw new InvalidDataException("trustedPeer.pinnedIdentityPublicKey missing"));
            if (pinned.Length != 65) throw new InvalidDataException("trustedPeer pinned key length invalid");
            try { using ECDsa key = ECDsa.Create(SecurityCrypto.PublicParameters(pinned)); _ = key.KeySize; }
            catch { throw new InvalidDataException("trustedPeer pinned key is not P-256"); }
            trust = new TrustedPeer(peerId, pinned, peer["revoked"]?.GetValue<bool>() ?? false);
        }
        return new EndpointContext(role, localId, localKey, localIdentityAvailable, trust);
    }

    private static Guid ParseUuid(string value) => Guid.TryParseExact(value, "D", out Guid id) && id != Guid.Empty
        ? id : throw new InvalidDataException("setup UUID invalid");
}

internal sealed class SecurityReferenceMachine
{
    private readonly LocalKeyProvider _keys;
    private readonly EndpointContext _endpoint;
    private OwnedPrivateKey? _pairingPrivate;
    private OwnedPrivateKey? _sessionPrivate;
    private TrustedPeer? _trustedPeer;
    private PairingOfferBody? _offer;
    private PairingResponseBody? _response;
    private byte[]? _pairingTranscript;
    private byte[]? _pairingHash;
    private DerivedPairing? _pairingDerived;
    private readonly HashSet<string> _confirmers = [];
    private SessionOfferBody? _sessionOffer;
    private SessionResponseBody? _sessionResponse;
    private byte[]? _sessionTranscript;
    private DerivedSession? _session;
    private readonly Dictionary<string, ulong> _receiveCounters = [];
    private long _elapsedSeconds;

    internal SecurityReferenceMachine(LocalKeyProvider keys, Guid defaultInitiatorId, Guid defaultResponderId, JsonObject? setup)
    {
        _keys = keys;
        _endpoint = EndpointContext.Parse(setup, keys, defaultInitiatorId, defaultResponderId);
        _trustedPeer = _endpoint.TrustedPeer;
        ConcurrentPairings = setup?["concurrentPairings"]?.GetValue<int>() ?? 0;
        FailureCount = setup?["failureCount"]?.GetValue<int>() ?? 0;
        Cooldown = setup?["cooldown"]?.GetValue<bool>() ?? false;
    }

    internal PairingState PairingState { get; private set; }
    internal SessionState SessionState { get; private set; }
    internal bool Trusted => _trustedPeer is not null;
    internal int ConcurrentPairings { get; }
    internal int FailureCount { get; }
    internal bool Cooldown { get; }
    internal bool PairingMaterialsCleared => _offer is null && _response is null && _pairingTranscript is null && _pairingHash is null && _pairingDerived is null && _confirmers.Count == 0;
    internal bool SessionMaterialsCleared => _sessionOffer is null && _sessionResponse is null && _sessionTranscript is null && _session is null && _receiveCounters.Count == 0;
    internal bool LocalPrivateKeysReleased => _pairingPrivate is null && _sessionPrivate is null;

    /// <summary>Teardown path: zero and drop every endpoint-owned secret, regardless of state.</summary>
    internal void Wipe() { ClearPairingSecrets(); ClearSessionSecrets(); }

    internal void Advance(long seconds) => _elapsedSeconds = checked(_elapsedSeconds + seconds);
    internal void RejectLocally()
    {
        if (PairingState is PairingState.Confirmed or PairingState.Cancelled) throw new ContractException("invalid_message", "Cannot reject completed pairing.");
        PairingState = PairingState.Cancelled; ClearPairingSecrets();
    }

    internal void ResetPairing()
    {
        if (PairingState is not (PairingState.Failed or PairingState.Cancelled or PairingState.Expired)) throw new ContractException("invalid_state", "Pairing reset is not allowed.");
        ClearPairingSecrets(); PairingState = PairingState.Idle; _elapsedSeconds = 0;
    }

    internal void ResetSession()
    {
        if (SessionState != SessionState.Failed) throw new ContractException("invalid_state", "Session reset is not allowed.");
        ClearSessionSecrets(); SessionState = SessionState.Idle;
    }

    internal string Receive(JsonObject envelopeObject)
    {
        WireEnvelope envelope;
        try { envelope = WireParser.Parse(envelopeObject); }
        catch (ContractException error)
        {
            string? type = envelopeObject["messageType"]?.GetValue<string>();
            bool semanticHandshakeFailure = error.Code is "downgrade_detected" or "unsupported_security_version" or "unsupported_sync_version" or "invalid_role";
            if (semanticHandshakeFailure && type?.StartsWith("pairing", StringComparison.Ordinal) == true)
            { PairingState = PairingState.Failed; ClearPairingSecrets(); }
            else if (semanticHandshakeFailure && type?.StartsWith("session", StringComparison.Ordinal) == true)
            { SessionState = SessionState.Failed; ClearSessionSecrets(); }
            throw;
        }
        switch (envelope.Body)
        {
            case PairingOfferBody offer: PairingStep(() => ReceiveOffer(offer)); break;
            case PairingResponseBody response: PairingStep(() => ReceiveResponse(response)); break;
            case PairingConfirmationBody confirmation: PairingStep(() => ReceiveConfirmation(confirmation)); break;
            case PairingCancelBody cancel: PairingStep(() => ReceiveCancel(cancel)); break;
            case SessionOfferBody offer: SessionStep(() => ReceiveSessionOffer(offer)); break;
            case SessionResponseBody response: SessionStep(() => ReceiveSessionResponse(response)); break;
            case SessionFinalizeBody finalize: SessionStep(() => ReceiveSessionFinalize(finalize)); break;
            case SecureFrameBody frame: ReceiveFrame(frame); break;
            case ErrorBody: break;
            default: throw new ContractException("unsupported_message_type", "Unsupported message.");
        }
        return CurrentState;
    }

    internal string CurrentState => SessionState != SessionState.Idle ? SessionState.ToString().ToLowerInvariant() : PairingState.ToString().ToLowerInvariant();

    private void ReceiveOffer(PairingOfferBody offer)
    {
        if (PairingState == PairingState.Failed) throw new ContractException("invalid_state", "Failed pairing must be reset before reuse.");
        if (PairingState != PairingState.Idle) throw new ContractException("pairing_limit", "Pairing already active.");
        if (ConcurrentPairings >= 3) throw new ContractException("pairing_limit", "Global pairing limit reached.");
        if (Cooldown || FailureCount >= 5) throw new ContractException("pairing_rate_limited", "Pairing cooldown active.");
        _offer = offer; _pairingPrivate = _keys.IssuePairingEphemeral(); PairingState = PairingState.Offer;
    }

    private void ReceiveResponse(PairingResponseBody response)
    {
        EnsureNotExpired();
        if (PairingState != PairingState.Offer || _offer is null) throw new ContractException("invalid_state", "Response is out of order.");
        RequireSame(_offer.PairingId, response.PairingId, "transcript_mismatch");
        Require(_offer.InitiatorId == response.InitiatorId && _offer.SyncVersion == response.SyncVersion, "transcript_mismatch");
        RequireSame(_offer.IdentityKey, response.InitiatorIdentityKey, "transcript_mismatch"); RequireSame(_offer.EphemeralKey, response.InitiatorEphemeralKey, "transcript_mismatch"); RequireSame(_offer.Nonce, response.InitiatorNonce, "transcript_mismatch");
        byte[] transcript = PairingTranscript(response);
        if (!SecurityCrypto.Verify(response.ResponderIdentityKey, transcript, response.ResponderSignature)) throw new ContractException("invalid_signature", "Responder signature failed.");
        _response = response;
        _pairingTranscript = transcript;
        _pairingHash = SHA256.HashData(_pairingTranscript);
        byte[] remoteEphemeral = _endpoint.LocalRole == "initiator" ? response.ResponderEphemeralKey : response.InitiatorEphemeralKey;
        OwnedPrivateKey own = _pairingPrivate ?? throw new ContractException("invalid_state", "No local pairing key is held.");
        byte[]? secret = null;
        try
        {
            secret = SecurityCrypto.SharedSecret(own.Parameters, remoteEphemeral);
            _pairingDerived = SecurityCrypto.DerivePairing(secret, _pairingHash);
        }
        finally
        {
            if (secret is not null) CryptographicOperations.ZeroMemory(secret);
            ReleasePairingPrivate(); // the temporary private key is single-use: gone as soon as the secret exists
        }
        PairingState = PairingState.AwaitingUserConfirmation;
    }

    private void ReceiveConfirmation(PairingConfirmationBody confirmation)
    {
        EnsureNotExpired();
        if (PairingState != PairingState.AwaitingUserConfirmation || _response is null || _pairingTranscript is null || _pairingHash is null || _pairingDerived is null)
            throw new ContractException("invalid_state", "Confirmation is out of order.");
        RequireSame(_response.PairingId, confirmation.PairingId, "transcript_mismatch");
        if (_confirmers.Contains(confirmation.ConfirmerRole)) throw new ContractException("duplicate_confirmation", "Duplicate confirmer.");
        byte[] publicKey = confirmation.ConfirmerRole == "initiator" ? _response.InitiatorIdentityKey : _response.ResponderIdentityKey;
        if (!SecurityCrypto.Verify(publicKey, _pairingTranscript, confirmation.Signature)) throw new ContractException("invalid_signature", "Confirmer signature failed.");
        byte[] key = confirmation.ConfirmerRole == "initiator" ? _pairingDerived.InitiatorConfirmationKey : _pairingDerived.ResponderConfirmationKey;
        byte role = confirmation.ConfirmerRole == "initiator" ? (byte)1 : (byte)2;
        byte[] expected = SecurityCrypto.ConfirmationMac(key, confirmation.PairingId, _pairingHash, role);
        bool matches = CryptographicOperations.FixedTimeEquals(expected, confirmation.ConfirmationMac); CryptographicOperations.ZeroMemory(expected);
        if (!matches) throw new ContractException("confirmation_mismatch", "Confirmation MAC failed.");
        _confirmers.Add(confirmation.ConfirmerRole);
        if (_confirmers.Count == 2)
        {
            Guid peerId = _endpoint.LocalRole == "initiator" ? _response.ResponderId : _response.InitiatorId;
            byte[] peerKey = _endpoint.LocalRole == "initiator" ? _response.ResponderIdentityKey : _response.InitiatorIdentityKey;
            _trustedPeer = new TrustedPeer(peerId, peerKey.ToArray(), false);
            PairingState = PairingState.Confirmed; ClearPairingSecrets();
        }
    }

    private void ReceiveCancel(PairingCancelBody cancel)
    {
        if (PairingState is PairingState.Idle or PairingState.Confirmed or PairingState.Cancelled) throw new ContractException("invalid_state", "Cancel is out of order.");
        if (_offer is null || !_offer.PairingId.SequenceEqual(cancel.PairingId)) throw new ContractException("transcript_mismatch", "Pairing ID mismatch.");
        PairingState = PairingState.Cancelled; ClearPairingSecrets();
    }

    private void ReceiveSessionOffer(SessionOfferBody offer)
    {
        EnsureTrusted();
        if (SessionState == SessionState.Failed) throw new ContractException("invalid_state", "Failed session must be reset before reuse.");
        if (SessionState != SessionState.Idle) throw new ContractException("invalid_state", "Session already active.");
        ValidateEndpointBinding(offer.InitiatorId, offer.ResponderId, offer.InitiatorIdentityKey, null);
        byte[] offerTranscript = SessionOfferTranscript(offer);
        if (!SecurityCrypto.Verify(offer.InitiatorIdentityKey, offerTranscript, offer.InitiatorSignature)) throw new ContractException("invalid_signature", "Session offer proof failed.");
        _sessionOffer = offer; _sessionPrivate = _keys.IssueSessionEphemeral(); SessionState = SessionState.Offer;
    }

    private void ReceiveSessionResponse(SessionResponseBody response)
    {
        EnsureTrusted();
        if (SessionState != SessionState.Offer || _sessionOffer is null) throw new ContractException("invalid_state", "Session response out of order.");
        RequireSame(_sessionOffer.HandshakeId, response.HandshakeId, "transcript_mismatch");
        Require(_sessionOffer.InitiatorId == response.InitiatorId && _sessionOffer.ResponderId == response.ResponderId && _sessionOffer.SyncVersion == response.SyncVersion, "transcript_mismatch");
        RequireSame(_sessionOffer.InitiatorIdentityKey, response.InitiatorIdentityKey, "transcript_mismatch");
        RequireSame(_sessionOffer.InitiatorEphemeralKey, response.InitiatorEphemeralKey, "transcript_mismatch"); RequireSame(_sessionOffer.InitiatorNonce, response.InitiatorNonce, "transcript_mismatch");
        ValidateEndpointBinding(response.InitiatorId, response.ResponderId, response.InitiatorIdentityKey, response.ResponderIdentityKey);
        byte[] transcript = SessionTranscript(response);
        if (!SecurityCrypto.Verify(response.ResponderIdentityKey, transcript, response.ResponderSignature)) throw new ContractException("invalid_signature", "Session responder proof failed.");
        _sessionResponse = response; _sessionTranscript = transcript;
        SessionState = SessionState.Response;
    }

    private void ReceiveSessionFinalize(SessionFinalizeBody finalize)
    {
        EnsureTrusted();
        if (SessionState != SessionState.Response || _sessionResponse is null || _sessionTranscript is null) throw new ContractException("invalid_state", "Session finalize out of order.");
        RequireSame(_sessionResponse.HandshakeId, finalize.HandshakeId, "transcript_mismatch");
        if (!SecurityCrypto.Verify(_sessionResponse.InitiatorIdentityKey, _sessionTranscript, finalize.InitiatorSignature)) throw new ContractException("invalid_signature", "Session initiator proof failed.");
        byte[] remoteEphemeral = _endpoint.LocalRole == "responder" ? _sessionResponse.InitiatorEphemeralKey : _sessionResponse.ResponderEphemeralKey;
        OwnedPrivateKey own = _sessionPrivate ?? throw new ContractException("invalid_state", "No local session key is held.");
        byte[]? secret = null;
        try
        {
            secret = SecurityCrypto.SharedSecret(own.Parameters, remoteEphemeral);
            _session = SecurityCrypto.DeriveSession(secret, SHA256.HashData(_sessionTranscript));
        }
        finally
        {
            if (secret is not null) CryptographicOperations.ZeroMemory(secret);
            ReleaseSessionPrivate();
        }
        SessionState = SessionState.Established;
    }

    private void ReceiveFrame(SecureFrameBody frame)
    {
        EnsureTrusted();
        if (SessionState != SessionState.Established || _session is null) throw new ContractException("invalid_session", "No established session.");
        if (!_session.SessionId.SequenceEqual(frame.SessionId)) throw new ContractException("invalid_session", "Session ID mismatch.");
        string allowedDirection = _endpoint.LocalRole == "responder" ? "initiatorToResponder" : "responderToInitiator";
        if (frame.Direction != allowedDirection) throw new ContractException("invalid_role", "Frame direction is not inbound for this endpoint.");
        if (_receiveCounters.TryGetValue(frame.Direction, out ulong highest) && frame.Counter <= highest) throw new ContractException("replay_detected", "Counter replay/backtrack.");
        byte direction = frame.Direction == "initiatorToResponder" ? (byte)1 : (byte)2;
        byte[] key = direction == 1 ? _session.InitiatorToResponderKey : _session.ResponderToInitiatorKey;
        byte[] prefix = direction == 1 ? _session.InitiatorToResponderNoncePrefix : _session.ResponderToInitiatorNoncePrefix;
        byte[] nonce = SecurityCrypto.Nonce(prefix, frame.Counter);
        byte[] aad = SecurityCrypto.Aad(frame.SessionId, direction, frame.Counter, frame.InnerMessageType, frame.Ciphertext.Length);
        try
        {
            using var aes = new AesGcm(key, 16); byte[] plaintext = new byte[frame.Ciphertext.Length];
            aes.Decrypt(nonce, frame.Ciphertext, frame.Tag, plaintext, aad); CryptographicOperations.ZeroMemory(plaintext);
        }
        catch (AuthenticationTagMismatchException) { throw new ContractException("authentication_failed", "Frame authentication failed."); }
        _receiveCounters[frame.Direction] = frame.Counter;
    }

    private byte[] PairingTranscript(PairingResponseBody r) => SecurityCrypto.Transcript("ClipShelf pairing transcript v1",
        (1, SecurityCrypto.U16(1)), (2, SecurityCrypto.U16(r.SyncVersion)), (3, r.PairingId), (4, SecurityCrypto.GuidBytes(r.InitiatorId)), (5, SecurityCrypto.GuidBytes(r.ResponderId)),
        (6, new byte[] { 1 }), (7, new byte[] { 2 }), (8, r.InitiatorIdentityKey), (9, r.ResponderIdentityKey), (10, r.InitiatorEphemeralKey), (11, r.ResponderEphemeralKey), (12, r.InitiatorNonce), (13, r.ResponderNonce));
    private byte[] SessionOfferTranscript(SessionOfferBody o) => SecurityCrypto.Transcript("ClipShelf session offer v1",
        (1, SecurityCrypto.U16(1)), (2, SecurityCrypto.U16(o.SyncVersion)), (3, o.HandshakeId), (4, SecurityCrypto.GuidBytes(o.InitiatorId)),
        (5, SecurityCrypto.GuidBytes(o.ResponderId)), (6, o.InitiatorIdentityKey), (7, o.InitiatorEphemeralKey), (8, o.InitiatorNonce));
    private byte[] SessionTranscript(SessionResponseBody r) => SecurityCrypto.Transcript("ClipShelf session transcript v1",
        (1, SecurityCrypto.U16(1)), (2, SecurityCrypto.U16(r.SyncVersion)), (3, r.HandshakeId), (4, SecurityCrypto.GuidBytes(r.InitiatorId)), (5, SecurityCrypto.GuidBytes(r.ResponderId)),
        (6, new byte[] { 1 }), (7, new byte[] { 2 }), (8, r.InitiatorIdentityKey), (9, r.ResponderIdentityKey),
        (10, r.InitiatorEphemeralKey), (11, r.ResponderEphemeralKey), (12, r.InitiatorNonce), (13, r.ResponderNonce));
    private void EnsureNotExpired() { if (_elapsedSeconds > 120) { PairingState = PairingState.Expired; ClearPairingSecrets(); throw new ContractException("pairing_expired", "Pairing expired."); } }
    private void EnsureTrusted()
    {
        if (!_endpoint.LocalIdentityAvailable) throw new ContractException("invalid_key_material", "Local identity is unavailable.");
        if (_trustedPeer is null) throw new ContractException("unpaired_peer", "Peer is not trusted.");
        if (_trustedPeer.Revoked) throw new ContractException("revoked_peer", "Peer is revoked.");
    }
    private void ValidateEndpointBinding(Guid initiatorId, Guid responderId, byte[] initiatorIdentity, byte[]? responderIdentity)
    {
        EnsureTrusted(); TrustedPeer peer = _trustedPeer!;
        Guid localId = _endpoint.LocalRole == "initiator" ? initiatorId : responderId;
        Guid peerId = _endpoint.LocalRole == "initiator" ? responderId : initiatorId;
        if (localId != _endpoint.LocalDeviceId || peerId != peer.DeviceId) throw new ContractException("invalid_device_id", "Session endpoint IDs do not match trust context.");
        if (_endpoint.LocalRole == "initiator")
        {
            if (!CryptographicOperations.FixedTimeEquals(_endpoint.LocalIdentityPublicKey, initiatorIdentity)) throw new ContractException("invalid_key_material", "Presented local identity differs from local identity.");
            if (responderIdentity is not null && !CryptographicOperations.FixedTimeEquals(peer.PinnedIdentityPublicKey, responderIdentity)) throw new ContractException("identity_key_changed", "Presented peer identity differs from pinned identity.");
        }
        else
        {
            if (!CryptographicOperations.FixedTimeEquals(peer.PinnedIdentityPublicKey, initiatorIdentity)) throw new ContractException("identity_key_changed", "Presented peer identity differs from pinned identity.");
            if (responderIdentity is not null && !CryptographicOperations.FixedTimeEquals(_endpoint.LocalIdentityPublicKey, responderIdentity)) throw new ContractException("invalid_key_material", "Presented local identity differs from local identity.");
        }
    }
    private void PairingStep(Action action)
    {
        try { action(); }
        catch (ContractException)
        {
            if (PairingState != PairingState.Expired) PairingState = PairingState.Failed;
            ClearPairingSecrets(); throw;
        }
    }
    private void SessionStep(Action action)
    {
        try { action(); }
        catch (ContractException) { SessionState = SessionState.Failed; ClearSessionSecrets(); throw; }
    }
    private void ReleasePairingPrivate() { _pairingPrivate?.Zero(); _pairingPrivate = null; }
    private void ReleaseSessionPrivate() { _sessionPrivate?.Zero(); _sessionPrivate = null; }
    private void ClearPairingSecrets()
    {
        ReleasePairingPrivate();
        if (_pairingDerived is not null) { CryptographicOperations.ZeroMemory(_pairingDerived.InitiatorConfirmationKey); CryptographicOperations.ZeroMemory(_pairingDerived.ResponderConfirmationKey); }
        _pairingDerived = null; _pairingHash = null; _pairingTranscript = null; _offer = null; _response = null; _confirmers.Clear();
    }
    private void ClearSessionSecrets()
    {
        ReleaseSessionPrivate();
        if (_session is not null)
        {
            CryptographicOperations.ZeroMemory(_session.InitiatorToResponderKey); CryptographicOperations.ZeroMemory(_session.ResponderToInitiatorKey);
            CryptographicOperations.ZeroMemory(_session.InitiatorToResponderNoncePrefix); CryptographicOperations.ZeroMemory(_session.ResponderToInitiatorNoncePrefix);
        }
        _session = null; _sessionOffer = null; _sessionResponse = null; _sessionTranscript = null; _receiveCounters.Clear();
    }
    private static void Require(bool condition, string code) { if (!condition) throw new ContractException(code, code); }
    private static void RequireSame(byte[] a, byte[] b, string code) => Require(a.SequenceEqual(b), code);
}

internal sealed record FixtureExecution(string Scenario, bool Accepted, string? ErrorCode, string FinalState,
    IReadOnlyList<string> Operations, IReadOnlyList<string> ObservedErrors, bool PairingMaterialsCleared,
    bool SessionMaterialsCleared, bool PrivateKeysReleased, bool IssuedPrivateKeysZeroed, int IssuedPrivateKeyCount,
    bool PrivateKeysZeroedAfterTeardown, bool? MutationRepairAccepted = null);

internal static class ExecutableFixtureRunner
{
    internal static FixtureExecution Execute(JsonObject fixture, IReadOnlyDictionary<string, FixtureWorld> worlds)
    {
        string scenario = fixture["scenario"]?.GetValue<string>() ?? throw new InvalidDataException("fixture scenario missing");
        JsonObject? setup = fixture["setup"] as JsonObject;
        string[] attemptNames = (setup?["keyAttempts"] as JsonArray)?.Select(n => n?.GetValue<string>() ?? throw new InvalidDataException("keyAttempts entry invalid")).ToArray() ?? ["primary"];
        FixtureWorld World(string name) => worlds.TryGetValue(name, out FixtureWorld? w) ? w : throw new InvalidDataException("unknown key attempt: " + name);
        using var provider = new LocalKeyProvider(EndpointContext.RoleOf(setup), attemptNames.Select(n => World(n).Keys).ToArray());
        VectorInputs defaults = World("primary").Inputs;
        var machine = new SecurityReferenceMachine(provider, defaults.InitiatorDeviceId, defaults.ResponderDeviceId, setup);
        var operations = new List<string>();
        var observedErrors = new List<string>();
        try
        {
            foreach (JsonNode? node in fixture["operations"]?.AsArray() ?? throw new InvalidDataException("operations missing"))
            {
                JsonObject operation = node?.AsObject() ?? throw new InvalidDataException("operation must be object");
                string kind = operation["kind"]?.GetValue<string>() ?? throw new InvalidDataException("operation kind missing");
                switch (kind)
                {
                    case "receive":
                        JsonObject envelope = operation["message"]?.AsObject() ?? throw new InvalidDataException("message missing");
                        operations.Add("receive:" + (envelope["messageType"]?.GetValue<string>() ?? "unknown")); machine.Receive(envelope); break;
                    case "receiveContinueAfterError":
                        JsonObject attempted = operation["message"]?.AsObject() ?? throw new InvalidDataException("message missing");
                        operations.Add("receiveContinueAfterError:" + (attempted["messageType"]?.GetValue<string>() ?? "unknown"));
                        try { machine.Receive(attempted); }
                        catch (ContractException error) { observedErrors.Add(error.Code); }
                        break;
                    case "receiveExpectedError":
                        JsonObject negative = operation["message"]?.AsObject() ?? throw new InvalidDataException("message missing");
                        string expectedCode = operation["errorCode"]?.GetValue<string>() ?? throw new InvalidDataException("errorCode missing");
                        operations.Add("receiveExpectedError:" + (negative["messageType"]?.GetValue<string>() ?? "unknown"));
                        try { machine.Receive(negative); throw new InvalidDataException("expected contract error was not produced"); }
                        catch (ContractException error) when (error.Code == expectedCode) { }
                        break;
                    case "advanceTime": operations.Add("advanceTime"); machine.Advance(operation["seconds"]?.GetValue<long>() ?? throw new InvalidDataException("seconds missing")); break;
                    case "localReject": operations.Add("localReject"); machine.RejectLocally(); break;
                    case "resetPairing": operations.Add("resetPairing"); machine.ResetPairing(); break;
                    case "resetSession": operations.Add("resetSession"); machine.ResetSession(); break;
                    case "assertSecurityState":
                        string expectedState = operation["state"]?.GetValue<string>() ?? throw new InvalidDataException("state missing");
                        bool pairingCleared = operation["pairingMaterialsCleared"]?.GetValue<bool>() ?? throw new InvalidDataException("pairingMaterialsCleared missing");
                        bool sessionCleared = operation["sessionMaterialsCleared"]?.GetValue<bool>() ?? throw new InvalidDataException("sessionMaterialsCleared missing");
                        if (machine.CurrentState != expectedState || machine.PairingMaterialsCleared != pairingCleared || machine.SessionMaterialsCleared != sessionCleared)
                            throw new InvalidDataException("security state assertion failed");
                        if (operation["ephemeralKeysReleased"]?.GetValue<bool>() is bool keysReleased
                            && (machine.LocalPrivateKeysReleased != keysReleased || provider.AllIssuedZeroed != keysReleased))
                            throw new InvalidDataException("private key release assertion failed");
                        operations.Add("assertSecurityState:" + expectedState); break;
                    default: throw new InvalidDataException("unknown operation kind: " + kind);
                }
            }
            return Finish();
        }
        catch (ContractException error)
        {
            observedErrors.Add(error.Code);
            return Finish();
        }

        FixtureExecution Finish()
        {
            string state = machine.CurrentState; bool pairingCleared = machine.PairingMaterialsCleared, sessionCleared = machine.SessionMaterialsCleared;
            bool released = machine.LocalPrivateKeysReleased, zeroed = provider.AllIssuedZeroed; int issued = provider.IssuedCount;
            machine.Wipe(); // teardown path: must always leave no private key behind
            bool wiped = machine.LocalPrivateKeysReleased && provider.AllIssuedZeroed;
            return new FixtureExecution(scenario, observedErrors.Count == 0, observedErrors.FirstOrDefault(), state, operations, observedErrors,
                pairingCleared, sessionCleared, released, zeroed, issued, wiped);
        }
    }

    internal static JsonObject ApplyRepair(JsonObject fixture)
    {
        JsonObject clone = JsonNode.Parse(fixture.ToJsonString())!.AsObject();
        JsonObject repair = clone["repair"]?.AsObject() ?? throw new InvalidDataException("invalid fixture lacks repair");
        string pointer = repair["path"]?.GetValue<string>() ?? throw new InvalidDataException("repair path missing");
        JsonNode? value = repair["value"]?.DeepClone();
        string[] parts = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Replace("~1", "/").Replace("~0", "~")).ToArray();
        JsonNode current = clone;
        for (int i = 0; i < parts.Length - 1; i++) current = current is JsonArray a ? a[int.Parse(parts[i], CultureInfo.InvariantCulture)]! : current[parts[i]]!;
        if (current is JsonArray array) array[int.Parse(parts[^1], CultureInfo.InvariantCulture)] = value; else current[parts[^1]] = value;
        clone.Remove("repair"); return clone;
    }
}
