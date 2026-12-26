# ClipShelf Sync Security v1 threat model

## Assets and security goals

The future product must protect clipboard plaintext in transit, device identity private keys, pairing/session secrets, trusted-peer state, permissions, and revocation state. A peer is trusted only after both users explicitly initiate pairing, compare the same short authentication string (SAS), and confirm. Discovery is never trust.

The protocol is designed to resist passive LAN interception, active man-in-the-middle modification, unauthenticated devices, transcript tampering, protocol downgrade, replay across counters or sessions, pairing floods, and reconnect attempts by revoked or identity-changed peers. Clipboard data is forbidden before authentication and completed pairing.

## Trust assumptions and exclusions

The user can securely compare the SAS displayed by two devices and notices a mismatch. The operating system's cryptographic implementation and secure random generator are trusted. The protocol does not claim to protect against an attacker controlling the user's OS account, operating system, ClipShelf process, screen, input devices, or unlocked platform secret store. It does not conceal metadata inherent to a future transport. Denial of service can be rate-limited but not eliminated.

Remote wall-clock timestamps are informational only. Authentication, expiry, replay defense, and ordering must use transcript signatures, locally measured monotonic elapsed time, fresh nonces, session IDs, and counters—not the peer's time.

## Principal threats and controls

| Threat | Required control |
|---|---|
| Passive listener | Fresh P-256 ECDH plus AES-256-GCM |
| Active MITM | Both P-256 ECDSA identity signatures over one canonical transcript plus user-verified SAS |
| Downgrade | Security and sync versions are signed, KDF-bound, and authenticated as AAD |
| Forged/modified data | AES-GCM tag over ciphertext and canonical AAD |
| Replay | Fresh session ID, separate direction key/prefix, and strictly increasing UInt64 counter |
| Direction confusion | Endpoint role fixes the only permitted inbound direction before decryption; a valid opposite-direction ciphertext is rejected |
| Old device reconnect | Pinned identity proof and local revocation check before session acceptance |
| Continue after failed handshake | Fatal pairing/session errors enter `failed`, erase temporary material, and require an explicitly new flow |
| Pairing flood | One attempt per peer, three global attempts, five failures/10 minutes then 10-minute cooldown |
| Secret leakage | No secrets/SAS/full transcript in ordinary logs or errors; test vectors clearly marked test-only |
| Identity corruption | Fail closed when trust exists; never silently regenerate and continue syncing |

## Residual risks

SAS security depends on users comparing both displays and on an uncompromised UI. A six-symbol base-32 SAS offers 30 bits against an online active attacker per fresh pairing; attempt limits are therefore mandatory. Cryptographic soundness does not prove that a future network/UI integration is safe. This contract and validator are interoperability evidence, not a professional security audit.
