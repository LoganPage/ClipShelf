# ClipShelf Security/Pairing Protocol v1

Status: `draft-1`. This document is normative together with the JSON Schemas, fixtures, fixed vectors, and manifest under `sync-security/v1/`.

## 1. Scope

Version 1 defines device identity, explicit user-mediated pairing, authenticated reconnect, key derivation, encrypted frames, replay defense, revocation, and storage failure semantics. It defines no discovery, sockets, broadcast, transport, clipboard processing, UI, or production persistence. No clipboard content may be sent before authentication and pairing complete.

Implementations must use platform cryptography. They must not implement elliptic-curve arithmetic, SHA-256, AES, or random generation themselves. Normative standards are [NIST SP 800-56A Rev. 3](https://csrc.nist.gov/pubs/sp/800/56/a/r3/final), [RFC 5869](https://www.rfc-editor.org/rfc/rfc5869), and [NIST SP 800-38D](https://csrc.nist.gov/pubs/sp/800/38/d/final). Signatures use SHA-256 and fixed IEEE P1363 `r || s`, not DER. Public keys use the SEC1/X9.63 uncompressed P-256 form `0x04 || X(32) || Y(32)`. Binary fields in JSON use base64url without padding.

## 2. Primitive and integer rules

- Long-term identity: independent P-256 ECDSA signing key.
- Pairing and every reconnect: newly generated P-256 ECDH ephemeral key; identity private keys are never used for ECDH.
- ECDH input/output: validated P-256 points; raw fixed-width 32-byte big-endian shared secret.
- KDF: HKDF-SHA256 Extract then Expand. Labels, salt, info, and lengths below are mandatory.
- Data: AES-256-GCM with 96-bit nonce and 128-bit tag.
- Integers in canonical transcripts are unsigned big-endian with the exact width stated. JSON counters are interpreted as UInt64 and must not be rounded through a binary floating-point type.
- Device IDs are stable lowercase UUIDv4 strings and are not key fingerprints. Fingerprints are `sha256:` plus lowercase SHA-256 of the 65-byte identity public key.

## 2.1 Unique wire envelope

Every security message, without exception, is one UTF-8/no-BOM JSON object with exactly these top-level fields:

```json
{
  "securityProtocolVersion": 1,
  "messageType": "pairingOffer",
  "messageId": "00000000-0000-4000-8000-000000000001",
  "sentAtUtc": "2026-10-09T00:00:00.000Z",
  "body": {}
}
```

`messageId` and every device UUID are lowercase, nonzero, canonical UUIDv4 values. Specialized Schemas compose `envelope.schema.json#/$defs/base`, fix `messageType`, and close both envelope and body properties. Binary fields are canonical unpadded base64url and are additionally checked after decoding for their fixed byte size and, for P-256 keys, curve-point validity. Unknown security fields are rejected rather than silently excluded from a signed transcript.

## 3. Canonical transcript encoding

Signatures and KDFs never operate on serialized JSON. A transcript is:

1. `UInt32BE(labelByteLength) || ASCII(label)`;
2. `UInt16BE(fieldCount)`;
3. each field in ascending numeric tag order: `UInt16BE(tag) || UInt32BE(valueByteLength) || value`.

Repeated tags and unknown tags are invalid. UUID values are the 16 bytes represented by their 32 hexadecimal digits in display order (no .NET mixed-endian GUID layout). Versions are UInt16BE. Pairing/session identifiers are 16 random bytes. Roles are one byte (`1` initiator, `2` responder). Nonces are 32 random bytes. Public keys are 65 bytes.

The pairing transcript label is `ClipShelf pairing transcript v1`; tags are: security version 1, sync version 2, pairing ID 3, initiator device ID 4, responder device ID 5, initiator role 6, responder role 7, initiator identity key 8, responder identity key 9, initiator ephemeral key 10, responder ephemeral key 11, initiator nonce 12, responder nonce 13. Both peers sign these exact bytes. The responder signature appears in the response and the initiator signature in confirmation; both signatures must verify before trust is stored.

The reconnect transcript uses label `ClipShelf session transcript v1` and the same tags, with tag 3 being a new session-handshake ID and tags 10–13 being newly generated session values. Both pinned identity keys sign it.

The initiator also signs the independently producible offer transcript before a responder accepts handshake state. Its label is `ClipShelf session offer v1`; tags are security version 1, sync version 2, handshake ID 3, initiator device ID 4, responder device ID 5, presented initiator identity key 6, initiator ephemeral key 7, and initiator nonce 8. The identity public key is therefore an authenticated wire input, not a fixture-side conclusion.

## 4. Pairing state machine

States are `idle`, `offer`, `response`, `awaiting-user-confirmation`, `confirmed`, `cancelled`, `expired`, and `failed`.

1. `pairingOffer` is sent initiator → responder in `idle`; success enters `offer`.
2. `pairingResponse` is sent responder → initiator in `offer`. It echoes the initiator fields, adds responder fields and the responder signature over the complete transcript; success enters `awaiting-user-confirmation`.
3. Each side derives and displays the same SAS. After a local user confirms a match, that endpoint sends one `pairingConfirmation` with explicit `confirmerRole`, its transcript signature and the matching direction confirmation MAC.
4. The reference state records initiator and responder confirmation independently. One valid confirmation remains `awaiting-user-confirmation`; it never persists trust.
5. Only after two distinct, valid role confirmations is state `confirmed` and trust persistence allowed. Duplicate, wrong-role or out-of-order confirmation fails.
6. `pairingCancel` may be sent by either role only while pairing is active; it enters `cancelled` and destroys temporary material.

The attempt expires after 120 seconds measured locally using monotonic elapsed time. Only one active attempt per peer and three globally are allowed. Five failed attempts for one peer within 600 seconds cause a 600-second cooldown. Reject and cancellation enter `cancelled`; timeout enters `expired`. Transcript change, signature failure, role/version mismatch, confirmation MAC mismatch, duplicate confirmation, invalid ordering, or user disagreement enter `failed`. All three terminal outcomes clear the offer/response snapshot, transcript/hash, confirmation keys, ephemeral material and confirmation registry. A `failed` attempt cannot accept a later corrected message: a new attempt must explicitly reset to `idle` and use fresh production randomness. Pairing success stores only peer device ID, pinned identity public-key fingerprint/public key, granted permissions, creation time, and revocation state. It never stores ECDH private keys or SAS. A confirmer is recorded only after both its signature and role-specific confirmation MAC verify.

## 5. Pairing derivation and SAS

Let `TH = SHA256(pairingTranscript)` and `Z` be the raw 32-byte ECDH secret.

- `salt = SHA256(Canonical("ClipShelf pairing salt v1", tag1=TH))`
- `PRK = HKDF-Extract(salt, Z)`
- `sasBytes = HKDF-Expand(PRK, Canonical("ClipShelf pairing SAS v1", tag1=TH), 4)`
- confirmation keys are 32-byte HKDF-Expand outputs with labels `ClipShelf pairing confirm initiator v1` and `ClipShelf pairing confirm responder v1` and tag1=TH.

The SAS is the top 30 bits of `sasBytes` interpreted big-endian, split into six 5-bit indices in display order using alphabet `23456789ABCDEFGHJKLMNPQRSTUVWXYZ`. UI may insert a separator but comparison uses the six symbols. The SAS binds identities, roles, versions, ephemeral keys, pairing ID, and both nonces via `TH`.

A confirmation sends a MAC, never the confirmation key. Its bytes are `HMAC-SHA256(directionConfirmationKey, Canonical("ClipShelf pairing confirmation v1", tag1=pairingId, tag2=TH, tag3=roleByte, tag4=0x01))`; `0x01` means the local user confirmed a matching SAS. The initiator uses role byte 1 and the initiator confirmation key; the responder uses role byte 2 and the responder key. A reject is not represented as a positive MAC and immediately cancels the attempt.

## 6. Reconnect and session keys

An already paired peer must present the exact pinned identity key, must not be revoked, and must prove its private key by signing the fresh session transcript. Key change is `identity_key_changed`, not an automatic re-pair. A crash/reconnect always creates new ECDH keys, nonces, transcript, keys, and session ID.

Let `SH = SHA256(sessionTranscript)` and `Zs` be the session ECDH secret:

- `salt = SHA256(Canonical("ClipShelf session salt v1", tag1=SH))`
- `PRK = HKDF-Extract(salt, Zs)`
- 16-byte session ID label: `ClipShelf session id v1`
- 32-byte direction key labels: `ClipShelf key initiator-to-responder v1`, `ClipShelf key responder-to-initiator v1`
- 4-byte nonce-prefix labels: `ClipShelf nonce initiator-to-responder v1`, `ClipShelf nonce responder-to-initiator v1`

Every Expand info is the labeled canonical transcript with tag1=SH. Separate labels are mandatory.

Reconnect is an executable three-message exchange:

1. `sessionOffer` (initiator → responder) carries the new handshake ID, both device IDs, the presented initiator identity public key, initiator fresh ECDH public key/nonce, and an initiator signature over the offer transcript. The responder compares IDs and the presented identity key with its endpoint/trust context before verifying the proof; success moves `idle → offer`.
2. `sessionResponse` (responder → initiator) echoes the offer fields, carries both presented identity public keys, adds responder fresh ECDH public key/nonce, and signs the complete session transcript with the responder identity key. Each endpoint compares the local ID/key and peer ID/key to its own local identity and pinned trust record; success moves `offer → response`.
3. `sessionFinalize` (initiator → responder) carries the handshake ID and initiator signature over that identical transcript. Only after it verifies against the pinned initiator identity does the session move `response → established` and derive session material.

Response or finalize received before its prerequisite, a repeated step, endpoint ID mismatch, pinned identity change, transcript mismatch, revocation, or invalid signature enters `failed` and clears offer/response/transcript/derived-session/counter material. A corrected response or finalize cannot revive that handshake; an explicitly new reconnect must reset to `idle` and use new production randomness. `identity_key_changed` is produced only by comparing an authenticated, presented peer identity public key from `sessionOffer`/`sessionResponse` against the pinned trust record. No fixture-side boolean can assert that conclusion. No aggregate message assumes that both signatures exist before either side could have produced it.

## 7. Secure frames and replay

Each direction maintains one UInt64 counter, beginning at 1. On JSON wire it is a canonical unsigned decimal **string**, not a JSON number, so neither Swift nor C# may pass it through floating-point parsing. Leading zero, sign, decimal point, exponent, value above UInt64, zero, duplicate, backward, and `UInt64.MaxValue` are rejected; terminate/rekey before `UInt64.MaxValue`. A counter is accepted only if strictly greater than the previously authenticated counter for that direction and session. No key/nonce pair may be reused.

The 12-byte AES-GCM nonce is the direction's 4-byte derived prefix followed by `UInt64BE(counter)`. AAD is the canonical transcript labeled `ClipShelf secure frame AAD v1`: security version UInt16 tag1, sync version UInt16 tag2, session ID tag3, direction byte tag4, counter UInt64 tag5, ASCII message type tag6, plaintext byte length UInt32 tag7. This authenticates version, sync version, message type, session, direction, counter, and length. Frames from another session/direction, or any tag/AAD/ciphertext change, fail authentication. A failed frame never advances the receive counter.

Direction is constrained by local endpoint role before decryption: a responder accepts only `initiatorToResponder`; an initiator accepts only `responderToInitiator`. A frame encrypted correctly with the opposite-direction key is still rejected as `invalid_role`. Frame-level parse, session-ID, direction, counter, replay, or AEAD failures reject that frame and do not advance counters, but do not automatically destroy an otherwise established session. Implementations may apply a separate abuse policy to terminate a connection after repeated frame failures.

## 8. Revocation and identity storage contract

Revocation is local and immediate: mark the peer revoked, terminate sessions, erase session material, and reject future reconnects until explicit new pairing. A restored old backup must not clear a newer revocation known to the active installation; product design must use monotonic revocation metadata or require explicit recovery confirmation.

Future Windows storage protects the identity private key using DPAPI `CurrentUser`; future macOS storage uses Keychain access controls. This phase defines interfaces and failure behavior only and does not access either store. With no trusted-peer state, first-run may generate a new identity. With existing trust, a missing/corrupt/unprotectable key fails closed and must not silently regenerate. Identity reset/replacement is destructive and requires explicit confirmation, revokes existing pairings, and clears sessions. Non-secret metadata uses same-directory temporary write, flush, and atomic replacement.

## 9. Errors and logging

Stable error codes are enumerated in `schema/error.schema.json`. Ordinary logs and errors may contain the code, message ID, protocol version, state, and non-sensitive counts. They must not contain private keys, ECDH secret, session/confirmation keys, SAS, clipboard payload, or full canonical transcript. Test vector secrets exist only in files marked `testOnly` and `containsSecretMaterial`.

Failure classification is normative:

- **Ordinary parse rejection:** malformed standalone JSON/base64url/UUID/key-length input is rejected before state dispatch. If no authenticated handshake step was accepted, state remains unchanged and no new material exists. Semantic role/version failures associated with pairing or session messages fail that handshake.
- **Fatal pairing failure:** signature, transcript, role/version, confirmation MAC, duplicate confirmation, ordering and expiry/cancel policy terminate the attempt as described in section 4 and clear pairing material.
- **Fatal session-handshake failure:** trust binding, device ID, identity key, signature, transcript and ordering errors enter session `failed` and clear handshake/session temporary material.
- **Non-fatal established-frame rejection:** authentication, direction, session-ID, counter and replay errors reject only the frame, retain the established session, and never advance receive state.

## 10. Compatibility and validation status

Unknown message types and security versions are rejected. Unknown optional application metadata is ignored only outside signed/authenticated protocol objects; canonical protocol fields are closed and Schema uses `additionalProperties: false`. Version 2 may negotiate new capabilities but must not change v1 byte meanings.

The C# reference tool strongly parses every envelope, executes every fixture through the pairing/session/trust/replay state machine, performs the stated signature/MAC/AEAD operation, and compares the implementation-produced error code, final state, and pairing/session material-clearance flags. `scenario` is report metadata only. Every invalid fixture includes a data patch that restores its critical mutation; mutation-sensitivity validation requires the repaired execution to be accepted. Dedicated recovery fixtures assert that fatal failure cleared material, then explicitly reset and complete a new independent flow. Schema alignment checks compare the complete schema file set, envelope references, message constants, required fields, closed properties, fixed lengths, patterns and counter representation with parser expectations. Manifest validation requires an exact file-set match, UTF-8/no-BOM, LF-only, exactly one final LF, SHA-256, and Git clean-filter/blob byte equivalence.

A Swift implementation must independently reproduce every vector and state transition before interoperability is claimed. Passing these tests is not a professional security audit.
