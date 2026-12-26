using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace SyncSecurityContract;

internal static class ExecutableFixtureGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static int _messageId;

    internal static void Generate(string baseDir, VectorKeys keys, VectorInputs input, DerivedPairing pairing, DerivedSession session,
        byte[] pairingTranscript, byte[] pairingHash, byte[] initiatorSignature, byte[] responderSignature,
        byte[] sessionInitiatorSignature, byte[] sessionResponderSignature, CipherResult frame1, IReadOnlyDictionary<string, FixtureWorld> worlds)
    {
        string validDir = Path.Combine(baseDir, "fixtures", "valid"), invalidDir = Path.Combine(baseDir, "fixtures", "invalid");
        Directory.CreateDirectory(validDir); Directory.CreateDirectory(invalidDir);
        foreach (string path in Directory.EnumerateFiles(validDir, "*.json").Concat(Directory.EnumerateFiles(invalidDir, "*.json"))) File.Delete(path);
        _messageId = 0;

        JsonObject offer = Envelope("pairingOffer", new
        {
            syncProtocolVersion = 1, pairingId = B(input.PairingId), initiatorDeviceId = input.InitiatorDeviceId.ToString("D"), role = "initiator",
            initiatorIdentityPublicKey = B(SecurityCrypto.ExportX963(keys.InitiatorIdentity.Public)), initiatorEphemeralPublicKey = B(SecurityCrypto.ExportX963(keys.InitiatorEphemeral.Public)),
            initiatorNonce = B(input.InitiatorNonce), expiresInSeconds = 120
        });
        JsonObject response = Envelope("pairingResponse", new
        {
            syncProtocolVersion = 1, pairingId = B(input.PairingId), initiatorDeviceId = input.InitiatorDeviceId.ToString("D"), responderDeviceId = input.ResponderDeviceId.ToString("D"),
            initiatorRole = "initiator", responderRole = "responder", initiatorIdentityPublicKey = B(SecurityCrypto.ExportX963(keys.InitiatorIdentity.Public)),
            responderIdentityPublicKey = B(SecurityCrypto.ExportX963(keys.ResponderIdentity.Public)), initiatorEphemeralPublicKey = B(SecurityCrypto.ExportX963(keys.InitiatorEphemeral.Public)),
            responderEphemeralPublicKey = B(SecurityCrypto.ExportX963(keys.ResponderEphemeral.Public)), initiatorNonce = B(input.InitiatorNonce), responderNonce = B(input.ResponderNonce),
            responderSignature = B(responderSignature)
        });
        JsonObject initiatorConfirm = Confirmation("initiator", initiatorSignature, SecurityCrypto.ConfirmationMac(pairing.InitiatorConfirmationKey, input.PairingId, pairingHash, 1), input.PairingId);
        JsonObject responderConfirm = Confirmation("responder", responderSignature, SecurityCrypto.ConfirmationMac(pairing.ResponderConfirmationKey, input.PairingId, pairingHash, 2), input.PairingId);
        JsonObject cancel = Envelope("pairingCancel", new { pairingId = B(input.PairingId), cancellerRole = "initiator" });

        byte[] initiatorIdentityKey = SecurityCrypto.ExportX963(keys.InitiatorIdentity.Public);
        byte[] responderIdentityKey = SecurityCrypto.ExportX963(keys.ResponderIdentity.Public);
        byte[] sessionInitiatorEphemeralKey = SecurityCrypto.ExportX963(keys.SessionInitiatorEphemeral.Public);
        byte[] sessionOfferTranscript = SessionOfferTranscript(input, initiatorIdentityKey, sessionInitiatorEphemeralKey);
        byte[] sessionOfferSignature = SecurityCrypto.Sign(keys.InitiatorIdentity.Private, sessionOfferTranscript);
        JsonObject sessionOffer = Envelope("sessionOffer", new
        {
            syncProtocolVersion = 1, sessionHandshakeId = B(input.SessionHandshakeId), initiatorDeviceId = input.InitiatorDeviceId.ToString("D"), responderDeviceId = input.ResponderDeviceId.ToString("D"),
            initiatorIdentityPublicKey = B(initiatorIdentityKey), initiatorEphemeralPublicKey = B(sessionInitiatorEphemeralKey), initiatorNonce = B(input.SessionInitiatorNonce),
            initiatorSignature = B(sessionOfferSignature)
        });
        JsonObject sessionResponse = Envelope("sessionResponse", new
        {
            syncProtocolVersion = 1, sessionHandshakeId = B(input.SessionHandshakeId), initiatorDeviceId = input.InitiatorDeviceId.ToString("D"), responderDeviceId = input.ResponderDeviceId.ToString("D"),
            initiatorIdentityPublicKey = B(initiatorIdentityKey), responderIdentityPublicKey = B(responderIdentityKey), initiatorEphemeralPublicKey = B(sessionInitiatorEphemeralKey), responderEphemeralPublicKey = B(SecurityCrypto.ExportX963(keys.SessionResponderEphemeral.Public)),
            initiatorNonce = B(input.SessionInitiatorNonce), responderNonce = B(input.SessionResponderNonce), responderSignature = B(sessionResponderSignature)
        });
        JsonObject sessionFinalize = Envelope("sessionFinalize", new { sessionHandshakeId = B(input.SessionHandshakeId), initiatorSignature = B(sessionInitiatorSignature) });
        JsonObject secure1 = Frame(session, frame1, 1, "initiatorToResponder");
        byte[] plaintext = Encoding.UTF8.GetBytes("ClipShelf secure frame test: 中文 😀\r\n");
        CipherResult cipher2 = SecurityCrypto.Encrypt(session.InitiatorToResponderKey, session.InitiatorToResponderNoncePrefix, session.SessionId, 1, 2, "textEvent", plaintext);
        CipherResult cipher3 = SecurityCrypto.Encrypt(session.InitiatorToResponderKey, session.InitiatorToResponderNoncePrefix, session.SessionId, 1, 3, "textEvent", plaintext);
        JsonObject secure2 = Frame(session, cipher2, 2, "initiatorToResponder"), secure3 = Frame(session, cipher3, 3, "initiatorToResponder");
        CipherResult reverseCipher = SecurityCrypto.Encrypt(session.ResponderToInitiatorKey, session.ResponderToInitiatorNoncePrefix, session.SessionId, 2, 1, "textEvent", plaintext);
        JsonObject cryptographicallyValidWrongDirection = Frame(session, reverseCipher, 1, "responderToInitiator");

        JsonArray pairingPrefix = Ops(Receive(offer), Receive(response));
        JsonArray pairingComplete = Ops(Receive(offer), Receive(response), Receive(initiatorConfirm), Receive(responderConfirm));
        JsonArray sessionPrefix = Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize));

        (JsonObject rOffer, JsonObject rResponse, JsonObject rInitiatorConfirm, JsonObject rResponderConfirm) = BuildPairingRecovery(worlds["pairingRecovery"]);
        (JsonObject rSessionOffer, JsonObject rSessionResponse, JsonObject rSessionFinalize, JsonObject rSecure1) = BuildSessionRecovery(worlds["sessionRecovery"]);

        Valid(validDir, "pairing-offer", "pairing_offer", Ops(Receive(offer)), "offer");
        Valid(validDir, "pairing-response", "pairing_response", Clone(pairingPrefix), "awaitinguserconfirmation");
        Valid(validDir, "single-confirmation", "single_confirmation", Ops(Receive(offer), Receive(response), Receive(initiatorConfirm)), "awaitinguserconfirmation");
        Valid(validDir, "pairing-complete", "pairing_complete", Ops(Receive(offer), Receive(response), Receive(initiatorConfirm), Receive(responderConfirm), AssertState("confirmed", true, true, true)), "confirmed");
        Valid(validDir, "pairing-cancel", "pairing_cancel", Ops(Receive(offer), AssertState("offer", false, true, false), Receive(cancel), AssertState("cancelled", true, true, true)), "cancelled");
        JsonObject trustedResponder = TrustedSetup("responder", input, initiatorIdentityKey, responderIdentityKey);
        JsonObject trustedInitiator = TrustedSetup("initiator", input, initiatorIdentityKey, responderIdentityKey);
        Valid(validDir, "session-offer", "session_offer", Ops(Receive(sessionOffer)), "offer", Clone(trustedResponder));
        Valid(validDir, "session-response", "session_response", Ops(Receive(sessionOffer), Receive(sessionResponse)), "response", Clone(trustedResponder));
        Valid(validDir, "session-established", "session_established", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), AssertState("established", true, false, true)), "established", Clone(trustedResponder));
        Valid(validDir, "secure-frame", "secure_frame", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(secure1)), "established", Clone(trustedResponder));
        Valid(validDir, "secure-frame-reverse", "secure_frame_reverse", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(cryptographicallyValidWrongDirection)), "established", Clone(trustedInitiator));
        Valid(validDir, "counter-forward", "counter_forward", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(secure1), Receive(secure2), Receive(secure3)), "established", Clone(trustedResponder));
        // Recovery: the second attempt shares NOTHING with the failed one (identities, device IDs, ephemeral keys, IDs, nonces, messages),
        // and the endpoint must have zeroed the first attempt's private key before the second attempt starts.
        Valid(validDir, "pairing-failure-new-attempt", "pairing_failure_new_attempt", Ops(
            Receive(offer), AssertState("offer", false, true, false),
            ReceiveExpectedError(Mutate(response, "/body/responderSignature", B(Flip(responderSignature))), "invalid_signature"), AssertState("failed", true, true, true),
            ResetPairing(), AssertState("idle", true, true, true),
            Receive(rOffer), Receive(rResponse), AssertState("awaitinguserconfirmation", false, true, true),
            Receive(rInitiatorConfirm), Receive(rResponderConfirm), AssertState("confirmed", true, true, true)), "confirmed",
            new JsonObject { ["keyAttempts"] = new JsonArray("primary", "pairingRecovery") });
        JsonObject reconnectSetup = Clone(trustedResponder); reconnectSetup["keyAttempts"] = new JsonArray("primary", "sessionRecovery");
        Valid(validDir, "session-failure-new-reconnect", "session_failure_new_reconnect", Ops(
            Receive(sessionOffer), AssertState("offer", true, false, false),
            ReceiveExpectedError(Mutate(sessionResponse, "/body/responderSignature", B(Flip(sessionResponderSignature))), "invalid_signature"), AssertState("failed", true, true, true),
            ResetSession(), AssertState("idle", true, true, true),
            Receive(rSessionOffer), Receive(rSessionResponse), Receive(rSessionFinalize), AssertState("established", true, false, true),
            Receive(rSecure1)), "established", reconnectSetup);
        Valid(validDir, "protocol-error", "protocol_error", Ops(Receive(Envelope("error", new { code = "invalid_message", relatedMessageId = "00000000-0000-4000-8000-000000000001", message = "Invalid security message." }))), "idle");

        InvalidMutation(invalidDir, "identity-signature-invalid", "signature_invalid", Ops(Receive(offer), Receive(Mutate(response, "/body/responderSignature", B(Flip(responderSignature))))),
            "invalid_signature", "/operations/1/message/body/responderSignature", B(responderSignature));
        InvalidMutation(invalidDir, "wrong-role", "wrong_role", Ops(Receive(offer), Receive(Mutate(response, "/body/responderRole", "initiator"))),
            "invalid_role", "/operations/1/message/body/responderRole", "responder");
        InvalidMutation(invalidDir, "nonce-modified", "nonce_modified", Ops(Receive(offer), Receive(Mutate(response, "/body/initiatorNonce", B(Flip(input.InitiatorNonce))))),
            "transcript_mismatch", "/operations/1/message/body/initiatorNonce", B(input.InitiatorNonce));
        InvalidMutation(invalidDir, "transcript-field-modified", "transcript_field_modified", Ops(Receive(offer), Receive(Mutate(response, "/body/responderNonce", B(Flip(input.ResponderNonce))))),
            "invalid_signature", "/operations/1/message/body/responderNonce", B(input.ResponderNonce));
        InvalidMutation(invalidDir, "ephemeral-public-key-modified", "public_key_modified", Ops(Receive(offer), Receive(Mutate(response, "/body/initiatorEphemeralPublicKey", B(SecurityCrypto.ExportX963(keys.SessionInitiatorEphemeral.Public))))),
            "transcript_mismatch", "/operations/1/message/body/initiatorEphemeralPublicKey", B(SecurityCrypto.ExportX963(keys.InitiatorEphemeral.Public)));
        JsonObject downgraded = Mutate(offer, "/securityProtocolVersion", 0);
        InvalidMutation(invalidDir, "version-downgrade", "version_downgrade", Ops(Receive(downgraded)), "downgrade_detected", "/operations/0/message/securityProtocolVersion", 1);
        InvalidMutation(invalidDir, "sync-version-downgrade", "sync_version_downgrade", Ops(Receive(Mutate(offer, "/body/syncProtocolVersion", 0))), "downgrade_detected", "/operations/0/message/body/syncProtocolVersion", 1);
        byte[] invalidConfirmationMac = Flip(SecurityCrypto.ConfirmationMac(pairing.InitiatorConfirmationKey, input.PairingId, pairingHash, 1));
        InvalidMutation(invalidDir, "confirmation-mac-invalid", "confirmation_mac_invalid", Ops(Receive(offer), Receive(response), ReceiveContinue(Mutate(initiatorConfirm, "/body/confirmationMac", B(invalidConfirmationMac))), Receive(initiatorConfirm)),
            "confirmation_mismatch", "/operations", Clone(pairingComplete));
        InvalidMutation(invalidDir, "confirmation-role-invalid", "confirmation_role_invalid", Ops(Receive(offer), Receive(response), Receive(Mutate(initiatorConfirm, "/body/confirmerRole", "other"))),
            "invalid_role", "/operations/2/message/body/confirmerRole", "initiator");
        InvalidMutation(invalidDir, "confirmation-out-of-order", "confirmation_out_of_order", Ops(Receive(initiatorConfirm)), "invalid_state", "/operations", Clone(pairingComplete));
        InvalidMutation(invalidDir, "duplicate-confirmation", "duplicate_confirmation", Ops(Receive(offer), Receive(response), Receive(initiatorConfirm), Receive(initiatorConfirm)),
            "duplicate_confirmation", "/operations/3/message", responderConfirm.DeepClone());
        InvalidMutation(invalidDir, "pairing-expired", "pairing_expired", Ops(Receive(offer), Advance(121), Receive(response)), "pairing_expired", "/operations/1/seconds", 120, null, "expired");
        InvalidMutation(invalidDir, "pairing-limit", "pairing_limit", Ops(Receive(offer)), "pairing_limit", "/setup/concurrentPairings", 2, PairingSetup(concurrentPairings: 3));
        InvalidMutation(invalidDir, "duplicate-pairing-offer", "duplicate_pairing_offer", Ops(Receive(offer), Receive(offer)), "pairing_limit", "/operations", Ops(Receive(offer)));
        InvalidMutation(invalidDir, "pairing-rate-limited", "pairing_rate_limited", Ops(Receive(offer)), "pairing_rate_limited", "/setup/failureCount", 4, PairingSetup(failureCount: 5));
        InvalidMutation(invalidDir, "user-rejected-then-confirm", "cancelled_confirmation", Ops(Receive(offer), Receive(response), LocalReject(), AssertState("cancelled", true, true, true), Receive(initiatorConfirm)), "invalid_state", "/operations", Clone(pairingComplete));

        InvalidMutation(invalidDir, "session-response-out-of-order", "session_response_out_of_order", Ops(Receive(sessionResponse)), "invalid_state", "/operations", Clone(sessionPrefix), Clone(trustedResponder));
        InvalidMutation(invalidDir, "session-finalize-out-of-order", "session_finalize_out_of_order", Ops(Receive(sessionOffer), Receive(sessionFinalize)), "invalid_state", "/operations", Clone(sessionPrefix), Clone(trustedResponder));
        InvalidMutation(invalidDir, "session-signature-invalid", "session_signature_invalid", Ops(Receive(sessionOffer), ReceiveContinue(Mutate(sessionResponse, "/body/responderSignature", B(Flip(sessionResponderSignature)))), Receive(sessionFinalize)), "invalid_signature", "/operations", Clone(sessionPrefix), Clone(trustedResponder));

        InvalidFrame(invalidDir, "ciphertext-tampered", "ciphertext_tampered", sessionPrefix, secure1, "/body/ciphertext", B(Flip(frame1.Ciphertext)), B(frame1.Ciphertext), "authentication_failed", Clone(trustedResponder));
        InvalidFrame(invalidDir, "aad-tampered", "aad_tampered", sessionPrefix, secure1, "/body/innerMessageType", "ack", "textEvent", "authentication_failed", Clone(trustedResponder));
        InvalidFrame(invalidDir, "tag-tampered", "tag_tampered", sessionPrefix, secure1, "/body/tag", B(Flip(frame1.Tag)), B(frame1.Tag), "authentication_failed", Clone(trustedResponder));
        InvalidMutation(invalidDir, "wrong-direction", "wrong_direction", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(cryptographicallyValidWrongDirection)), "invalid_role", "/operations/3/message", secure1.DeepClone(), Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "wrong-direction-initiator", "wrong_direction_initiator", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(secure1)), "invalid_role", "/operations/3/message", cryptographicallyValidWrongDirection.DeepClone(), Clone(trustedInitiator), "established", true, false);
        InvalidFrame(invalidDir, "wrong-session", "wrong_session", sessionPrefix, secure1, "/body/sessionId", B(Flip(session.SessionId)), B(session.SessionId), "invalid_session", Clone(trustedResponder));
        InvalidMutation(invalidDir, "counter-duplicate", "counter_duplicate", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(secure1), Receive(secure1)), "replay_detected", "/operations/4/message", secure2.DeepClone(), Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "counter-backward", "counter_backward", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(secure2), Receive(secure1)), "replay_detected", "/operations/4/message", secure3.DeepClone(), Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "counter-zero", "counter_zero", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/counter", "0"))), "replay_detected", "/operations/3/message/body/counter", "1", Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "counter-overflow", "counter_overflow", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/counter", ulong.MaxValue.ToString()))), "counter_overflow", "/operations/3/message/body/counter", "1", Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "counter-leading-zero", "counter_leading_zero", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/counter", "01"))), "invalid_counter", "/operations/3/message/body/counter", "1", Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "counter-negative", "counter_negative", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/counter", "-1"))), "invalid_counter", "/operations/3/message/body/counter", "1", Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "counter-too-large", "counter_too_large", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/counter", "18446744073709551616"))), "invalid_counter", "/operations/3/message/body/counter", "1", Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "old-session-replay", "old_session_replay", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/sessionId", B(Flip(session.SessionId))))), "invalid_session", "/operations/3/message/body/sessionId", B(session.SessionId), Clone(trustedResponder), "established", true, false);

        JsonObject untrustedResponder = EndpointSetup("responder", input, initiatorIdentityKey, responderIdentityKey, includeTrust: false);
        InvalidMutation(invalidDir, "unpaired-peer", "unpaired_peer", Ops(Receive(sessionOffer)), "unpaired_peer", "/setup", Clone(trustedResponder), untrustedResponder);
        JsonObject revokedResponder = TrustedSetup("responder", input, initiatorIdentityKey, responderIdentityKey, revoked: true);
        InvalidMutation(invalidDir, "revoked-peer", "revoked_peer", Ops(Receive(sessionOffer)), "revoked_peer", "/setup/endpoint/trustedPeer/revoked", false, revokedResponder);
        byte[] attackerIdentityKey = responderIdentityKey;
        byte[] attackerOfferTranscript = SessionOfferTranscript(input, attackerIdentityKey, sessionInitiatorEphemeralKey);
        byte[] attackerOfferSignature = SecurityCrypto.Sign(keys.ResponderIdentity.Private, attackerOfferTranscript);
        JsonObject changedIdentityOffer = Mutate(Mutate(sessionOffer, "/body/initiatorIdentityPublicKey", B(attackerIdentityKey)), "/body/initiatorSignature", B(attackerOfferSignature));
        InvalidMutation(invalidDir, "identity-public-key-changed", "identity_key_changed", Ops(Receive(changedIdentityOffer)), "identity_key_changed", "/operations/0/message", sessionOffer.DeepClone(), Clone(trustedResponder));
        JsonObject unavailableIdentity = TrustedSetup("responder", input, initiatorIdentityKey, responderIdentityKey, localIdentityAvailable: false);
        InvalidMutation(invalidDir, "identity-corrupt-with-trust", "identity_corrupt", Ops(Receive(sessionOffer)), "invalid_key_material", "/setup/endpoint/localIdentityAvailable", true, unavailableIdentity);
        InvalidMutation(invalidDir, "wrong-local-device-id", "wrong_local_device_id", Ops(Receive(Mutate(sessionOffer, "/body/responderDeviceId", "b0000000-0000-4000-8000-000000000099"))), "invalid_device_id", "/operations/0/message", sessionOffer.DeepClone(), Clone(trustedResponder));
        InvalidMutation(invalidDir, "wrong-peer-device-id", "wrong_peer_device_id", Ops(Receive(Mutate(sessionOffer, "/body/initiatorDeviceId", "a0000000-0000-4000-8000-000000000099"))), "invalid_device_id", "/operations/0/message", sessionOffer.DeepClone(), Clone(trustedResponder));

        InvalidMutation(invalidDir, "invalid-p256-point", "invalid_p256_point", Ops(Receive(Mutate(offer, "/body/initiatorIdentityPublicKey", B(new byte[65])))), "invalid_public_key", "/operations/0/message/body/initiatorIdentityPublicKey", offer["body"]!["initiatorIdentityPublicKey"]!.DeepClone(), null, "idle");
        InvalidMutation(invalidDir, "public-key-length", "public_key_length", Ops(Receive(Mutate(offer, "/body/initiatorIdentityPublicKey", B(new byte[64])))), "invalid_length", "/operations/0/message/body/initiatorIdentityPublicKey", offer["body"]!["initiatorIdentityPublicKey"]!.DeepClone(), null, "idle");
        InvalidMutation(invalidDir, "signature-length", "signature_length", Ops(Receive(offer), Receive(Mutate(response, "/body/responderSignature", B(new byte[63])))), "invalid_length", "/operations/1/message/body/responderSignature", B(responderSignature), null, "offer", false);
        InvalidMutation(invalidDir, "nonce-length", "nonce_length", Ops(Receive(Mutate(offer, "/body/initiatorNonce", B(new byte[31])))), "invalid_length", "/operations/0/message/body/initiatorNonce", B(input.InitiatorNonce), null, "idle");
        InvalidMutation(invalidDir, "tag-length", "tag_length", Ops(Receive(sessionOffer), Receive(sessionResponse), Receive(sessionFinalize), Receive(Mutate(secure1, "/body/tag", B(new byte[15])))), "invalid_length", "/operations/3/message/body/tag", B(frame1.Tag), Clone(trustedResponder), "established", true, false);
        InvalidMutation(invalidDir, "id-length", "id_length", Ops(Receive(Mutate(offer, "/body/pairingId", B(new byte[15])))), "invalid_length", "/operations/0/message/body/pairingId", B(input.PairingId), null, "idle");
        InvalidMutation(invalidDir, "base64url-padding", "base64url_padding", Ops(Receive(Mutate(offer, "/body/pairingId", B(input.PairingId) + "="))), "invalid_base64url", "/operations/0/message/body/pairingId", B(input.PairingId), null, "idle");
        InvalidMutation(invalidDir, "uuid-uppercase", "uuid_uppercase", Ops(Receive(Mutate(offer, "/body/initiatorDeviceId", "A0000000-0000-4000-8000-000000000001"))), "invalid_device_id", "/operations/0/message/body/initiatorDeviceId", input.InitiatorDeviceId.ToString("D"), null, "idle");
        InvalidMutation(invalidDir, "uuid-not-v4", "uuid_not_v4", Ops(Receive(Mutate(offer, "/body/initiatorDeviceId", "10000000-0000-1000-8000-000000000001"))), "invalid_device_id", "/operations/0/message/body/initiatorDeviceId", input.InitiatorDeviceId.ToString("D"), null, "idle");
        InvalidMutation(invalidDir, "uuid-zero", "uuid_zero", Ops(Receive(Mutate(offer, "/body/initiatorDeviceId", "00000000-0000-0000-0000-000000000000"))), "invalid_device_id", "/operations/0/message/body/initiatorDeviceId", input.InitiatorDeviceId.ToString("D"), null, "idle");
        InvalidMutation(invalidDir, "unexpected-property", "unexpected_property", Ops(Receive(AddProperty(offer, "/body", "extra", 1))), "invalid_message", "/operations/0/message", offer.DeepClone(), null, "idle");

        CryptographicOperations.ZeroMemory(cipher2.Ciphertext); CryptographicOperations.ZeroMemory(cipher2.Tag);
        CryptographicOperations.ZeroMemory(cipher3.Ciphertext); CryptographicOperations.ZeroMemory(cipher3.Tag);
        CryptographicOperations.ZeroMemory(reverseCipher.Ciphertext); CryptographicOperations.ZeroMemory(reverseCipher.Tag);
    }

    private static byte[] SessionOfferTranscript(VectorInputs input, byte[] identityKey, byte[] ephemeralKey) => SecurityCrypto.Transcript("ClipShelf session offer v1",
        (1, SecurityCrypto.U16(1)), (2, SecurityCrypto.U16(1)), (3, input.SessionHandshakeId), (4, SecurityCrypto.GuidBytes(input.InitiatorDeviceId)),
        (5, SecurityCrypto.GuidBytes(input.ResponderDeviceId)), (6, identityKey), (7, ephemeralKey), (8, input.SessionInitiatorNonce));
    private static JsonObject Confirmation(string role, byte[] signature, byte[] mac, byte[] pairingId) => Envelope("pairingConfirmation", new { pairingId = B(pairingId), confirmerRole = role, signature = B(signature), confirmationMac = B(mac) });
    private static JsonObject Frame(DerivedSession session, CipherResult cipher, ulong counter, string direction) => Envelope("secureFrame", new { syncProtocolVersion = 1, innerMessageType = "textEvent", sessionId = B(session.SessionId), direction, counter = counter.ToString(CultureInfo.InvariantCulture), ciphertext = B(cipher.Ciphertext), tag = B(cipher.Tag) });
    private static JsonObject Envelope(string type, object body)
    {
        _messageId++; string id = $"00000000-0000-4000-8000-{_messageId:000000000000}";
        return JsonSerializer.SerializeToNode(new { securityProtocolVersion = 1, messageType = type, messageId = id, sentAtUtc = "2026-10-09T00:00:00.000Z", body }, JsonOptions)!.AsObject();
    }
    private static JsonObject Receive(JsonObject message) => new() { ["kind"] = "receive", ["message"] = message.DeepClone() };
    private static JsonObject ReceiveContinue(JsonObject message) => new() { ["kind"] = "receiveContinueAfterError", ["message"] = message.DeepClone() };
    private static JsonObject ReceiveExpectedError(JsonObject message, string errorCode) => new() { ["kind"] = "receiveExpectedError", ["message"] = message.DeepClone(), ["errorCode"] = errorCode };
    private static JsonObject Advance(long seconds) => new() { ["kind"] = "advanceTime", ["seconds"] = seconds };
    private static JsonObject LocalReject() => new() { ["kind"] = "localReject" };
    private static JsonObject ResetPairing() => new() { ["kind"] = "resetPairing" };
    private static JsonObject ResetSession() => new() { ["kind"] = "resetSession" };
    private static JsonObject AssertState(string state, bool pairingCleared, bool sessionCleared, bool? ephemeralKeysReleased = null)
    {
        var assertion = new JsonObject {
            ["kind"] = "assertSecurityState", ["state"] = state, ["pairingMaterialsCleared"] = pairingCleared, ["sessionMaterialsCleared"] = sessionCleared };
        if (ephemeralKeysReleased.HasValue) assertion["ephemeralKeysReleased"] = ephemeralKeysReleased.Value;
        return assertion;
    }

    private static (JsonObject Offer, JsonObject Response, JsonObject InitiatorConfirm, JsonObject ResponderConfirm) BuildPairingRecovery(FixtureWorld world)
    {
        VectorKeys k = world.Keys; VectorInputs i = world.Inputs;
        byte[] transcript = SecurityCrypto.PairingTranscript(k, i); byte[] hash = SHA256.HashData(transcript);
        byte[] secret = SecurityCrypto.SharedSecret(k.InitiatorEphemeral.Private, SecurityCrypto.ExportX963(k.ResponderEphemeral.Public));
        DerivedPairing derived = SecurityCrypto.DerivePairing(secret, hash);
        byte[] initiatorSignature = SecurityCrypto.Sign(k.InitiatorIdentity.Private, transcript), responderSignature = SecurityCrypto.Sign(k.ResponderIdentity.Private, transcript);
        byte[] initiatorIdentity = SecurityCrypto.ExportX963(k.InitiatorIdentity.Public), responderIdentity = SecurityCrypto.ExportX963(k.ResponderIdentity.Public);
        byte[] initiatorEphemeral = SecurityCrypto.ExportX963(k.InitiatorEphemeral.Public), responderEphemeral = SecurityCrypto.ExportX963(k.ResponderEphemeral.Public);
        JsonObject offer = Envelope("pairingOffer", new
        {
            syncProtocolVersion = 1, pairingId = B(i.PairingId), initiatorDeviceId = i.InitiatorDeviceId.ToString("D"), role = "initiator",
            initiatorIdentityPublicKey = B(initiatorIdentity), initiatorEphemeralPublicKey = B(initiatorEphemeral), initiatorNonce = B(i.InitiatorNonce), expiresInSeconds = 120
        });
        JsonObject response = Envelope("pairingResponse", new
        {
            syncProtocolVersion = 1, pairingId = B(i.PairingId), initiatorDeviceId = i.InitiatorDeviceId.ToString("D"), responderDeviceId = i.ResponderDeviceId.ToString("D"),
            initiatorRole = "initiator", responderRole = "responder", initiatorIdentityPublicKey = B(initiatorIdentity), responderIdentityPublicKey = B(responderIdentity),
            initiatorEphemeralPublicKey = B(initiatorEphemeral), responderEphemeralPublicKey = B(responderEphemeral), initiatorNonce = B(i.InitiatorNonce), responderNonce = B(i.ResponderNonce),
            responderSignature = B(responderSignature)
        });
        JsonObject initiatorConfirm = Confirmation("initiator", initiatorSignature, SecurityCrypto.ConfirmationMac(derived.InitiatorConfirmationKey, i.PairingId, hash, 1), i.PairingId);
        JsonObject responderConfirm = Confirmation("responder", responderSignature, SecurityCrypto.ConfirmationMac(derived.ResponderConfirmationKey, i.PairingId, hash, 2), i.PairingId);
        CryptographicOperations.ZeroMemory(secret);
        CryptographicOperations.ZeroMemory(derived.InitiatorConfirmationKey); CryptographicOperations.ZeroMemory(derived.ResponderConfirmationKey);
        return (offer, response, initiatorConfirm, responderConfirm);
    }

    private static (JsonObject Offer, JsonObject Response, JsonObject Finalize, JsonObject Frame) BuildSessionRecovery(FixtureWorld world)
    {
        VectorKeys k = world.Keys; VectorInputs i = world.Inputs;
        byte[] transcript = SecurityCrypto.SessionTranscript(k, i);
        byte[] initiatorIdentity = SecurityCrypto.ExportX963(k.InitiatorIdentity.Public), responderIdentity = SecurityCrypto.ExportX963(k.ResponderIdentity.Public);
        byte[] initiatorEphemeral = SecurityCrypto.ExportX963(k.SessionInitiatorEphemeral.Public), responderEphemeral = SecurityCrypto.ExportX963(k.SessionResponderEphemeral.Public);
        byte[] offerSignature = SecurityCrypto.Sign(k.InitiatorIdentity.Private, SessionOfferTranscript(i, initiatorIdentity, initiatorEphemeral));
        byte[] responderSignature = SecurityCrypto.Sign(k.ResponderIdentity.Private, transcript), finalizeSignature = SecurityCrypto.Sign(k.InitiatorIdentity.Private, transcript);
        JsonObject offer = Envelope("sessionOffer", new
        {
            syncProtocolVersion = 1, sessionHandshakeId = B(i.SessionHandshakeId), initiatorDeviceId = i.InitiatorDeviceId.ToString("D"), responderDeviceId = i.ResponderDeviceId.ToString("D"),
            initiatorIdentityPublicKey = B(initiatorIdentity), initiatorEphemeralPublicKey = B(initiatorEphemeral), initiatorNonce = B(i.SessionInitiatorNonce), initiatorSignature = B(offerSignature)
        });
        JsonObject response = Envelope("sessionResponse", new
        {
            syncProtocolVersion = 1, sessionHandshakeId = B(i.SessionHandshakeId), initiatorDeviceId = i.InitiatorDeviceId.ToString("D"), responderDeviceId = i.ResponderDeviceId.ToString("D"),
            initiatorIdentityPublicKey = B(initiatorIdentity), responderIdentityPublicKey = B(responderIdentity), initiatorEphemeralPublicKey = B(initiatorEphemeral), responderEphemeralPublicKey = B(responderEphemeral),
            initiatorNonce = B(i.SessionInitiatorNonce), responderNonce = B(i.SessionResponderNonce), responderSignature = B(responderSignature)
        });
        JsonObject finalize = Envelope("sessionFinalize", new { sessionHandshakeId = B(i.SessionHandshakeId), initiatorSignature = B(finalizeSignature) });
        byte[] secret = SecurityCrypto.SharedSecret(k.SessionInitiatorEphemeral.Private, responderEphemeral);
        DerivedSession derived = SecurityCrypto.DeriveSession(secret, SHA256.HashData(transcript));
        byte[] plaintext = Encoding.UTF8.GetBytes("ClipShelf reconnect frame test: independent session keys");
        CipherResult cipher = SecurityCrypto.Encrypt(derived.InitiatorToResponderKey, derived.InitiatorToResponderNoncePrefix, derived.SessionId, 1, 1, "textEvent", plaintext);
        JsonObject frame = Frame(derived, cipher, 1, "initiatorToResponder");
        CryptographicOperations.ZeroMemory(secret); CryptographicOperations.ZeroMemory(plaintext);
        CryptographicOperations.ZeroMemory(derived.InitiatorToResponderKey); CryptographicOperations.ZeroMemory(derived.ResponderToInitiatorKey);
        CryptographicOperations.ZeroMemory(derived.InitiatorToResponderNoncePrefix); CryptographicOperations.ZeroMemory(derived.ResponderToInitiatorNoncePrefix);
        return (offer, response, finalize, frame);
    }
    private static JsonArray Ops(params JsonObject[] operations) { var a = new JsonArray(); foreach (JsonObject o in operations) a.Add(o); return a; }
    private static JsonArray Clone(JsonArray source) => JsonNode.Parse(source.ToJsonString())!.AsArray();
    private static JsonObject Clone(JsonObject source) => JsonNode.Parse(source.ToJsonString())!.AsObject();
    private static JsonObject PairingSetup(int? concurrentPairings = null, int? failureCount = null)
    {
        var o = new JsonObject(); if (concurrentPairings.HasValue) o["concurrentPairings"] = concurrentPairings.Value; if (failureCount.HasValue) o["failureCount"] = failureCount.Value; return o;
    }
    private static JsonObject TrustedSetup(string localRole, VectorInputs input, byte[] initiatorIdentityKey, byte[] responderIdentityKey, bool revoked = false, bool localIdentityAvailable = true)
        => EndpointSetup(localRole, input, initiatorIdentityKey, responderIdentityKey, true, revoked, localIdentityAvailable);
    private static JsonObject EndpointSetup(string localRole, VectorInputs input, byte[] initiatorIdentityKey, byte[] responderIdentityKey,
        bool includeTrust, bool revoked = false, bool localIdentityAvailable = true)
    {
        bool initiator = localRole == "initiator";
        var endpoint = new JsonObject {
            ["localRole"] = localRole,
            ["localDeviceId"] = (initiator ? input.InitiatorDeviceId : input.ResponderDeviceId).ToString("D"),
            ["localIdentityAvailable"] = localIdentityAvailable
        };
        if (includeTrust)
            endpoint["trustedPeer"] = new JsonObject {
                ["deviceId"] = (initiator ? input.ResponderDeviceId : input.InitiatorDeviceId).ToString("D"),
                ["pinnedIdentityPublicKey"] = B(initiator ? responderIdentityKey : initiatorIdentityKey),
                ["revoked"] = revoked
            };
        return new JsonObject { ["endpoint"] = endpoint };
    }
    private static void Valid(string dir, string name, string scenario, JsonArray operations, string finalState, JsonObject? setup = null) => Write(Path.Combine(dir, name + ".json"), new JsonObject { ["fixtureVersion"] = 1, ["scenario"] = scenario, ["setup"] = setup ?? new JsonObject(), ["operations"] = operations, ["expected"] = new JsonObject { ["accepted"] = true, ["finalState"] = finalState } });
    private static void InvalidMutation(string dir, string name, string scenario, JsonArray operations, string error, string repairPath, object? repairValue, JsonObject? setup = null,
        string finalState = "failed", bool pairingCleared = true, bool sessionCleared = true)
    {
        JsonNode? value = repairValue as JsonNode ?? JsonSerializer.SerializeToNode(repairValue, JsonOptions);
        Write(Path.Combine(dir, name + ".json"), new JsonObject { ["fixtureVersion"] = 1, ["scenario"] = scenario, ["setup"] = setup ?? new JsonObject(), ["operations"] = operations,
            ["expected"] = new JsonObject { ["accepted"] = false, ["errorCode"] = error, ["finalState"] = finalState, ["pairingMaterialsCleared"] = pairingCleared, ["sessionMaterialsCleared"] = sessionCleared },
            ["repair"] = new JsonObject { ["path"] = repairPath, ["value"] = value?.DeepClone() } });
    }
    private static void InvalidFrame(string dir, string name, string scenario, JsonArray prefix, JsonObject frame, string mutatePath, object bad, object good, string error, JsonObject setup)
    {
        JsonArray operations = Clone(prefix); operations.Add(Receive(Mutate(frame, mutatePath, bad)));
        InvalidMutation(dir, name, scenario, operations, error, "/operations/3/message" + mutatePath, good, setup, "established", true, false);
    }
    private static JsonObject Mutate(JsonObject source, string pointer, object? value)
    {
        JsonObject clone = JsonNode.Parse(source.ToJsonString())!.AsObject(); Set(clone, pointer, value as JsonNode ?? JsonSerializer.SerializeToNode(value, JsonOptions)); return clone;
    }
    private static JsonObject AddProperty(JsonObject source, string pointer, string name, object value)
    {
        JsonObject clone = JsonNode.Parse(source.ToJsonString())!.AsObject(); JsonNode current = Navigate(clone, pointer); current[name] = JsonSerializer.SerializeToNode(value); return clone;
    }
    private static void Set(JsonNode root, string pointer, JsonNode? value)
    {
        string[] parts = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries); JsonNode parent = root;
        for (int i = 0; i < parts.Length - 1; i++) parent = parent[parts[i]]!; parent[parts[^1]] = value?.DeepClone();
    }
    private static JsonNode Navigate(JsonNode root, string pointer) { JsonNode current = root; foreach (string part in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries)) current = current[part]!; return current; }
    private static string B(byte[] value) => SecurityCrypto.B64(value);
    private static byte[] Flip(byte[] value) { byte[] c = value.ToArray(); c[^1] ^= 1; return c; }
    private static void Write(string path, JsonObject value) => File.WriteAllText(path, value.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));
}
