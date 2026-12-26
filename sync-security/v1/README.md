# ClipShelf Sync Security/Pairing Protocol v1

This directory is the byte-level, cross-platform contract for authenticating and encrypting future ClipShelf device synchronization. It does **not** implement discovery, networking, product storage, clipboard access, or UI.

The normative human-readable contract is in [`../../docs/sync-security-v1.md`](../../docs/sync-security-v1.md); the threat model is in [`../../docs/sync-security-v1-threat-model.md`](../../docs/sync-security-v1-threat-model.md). Every message uses the same envelope. Specialized JSON Schemas constrain its `messageType` and `body`. Fixtures contain executable operation sequences, expected state/error, pairing/session material-clearance assertions and—only for invalid cases—a repair patch used to prove mutation sensitivity. Recovery fixtures also prove that a failed flow cannot continue and that a separately reset flow can start cleanly. Vectors contain fixed, explicitly test-only P-256 keys and reproducible cryptographic outputs.

Run the independent verifier from the repository root:

```powershell
dotnet run --project tools/SyncSecurityContract/SyncSecurityContract.csproj -c Release -- validate .
```

`manifest.json` hashes the exact LF-only, UTF-8/no-BOM bytes of every Schema, fixture, and vector. Neither the vector secrets nor derived test secrets may ever be reused in a product.
