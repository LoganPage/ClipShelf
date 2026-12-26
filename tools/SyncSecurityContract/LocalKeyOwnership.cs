using System.Security.Cryptography;

namespace SyncSecurityContract;

/// <summary>
/// One endpoint-owned temporary P-256 private key. The scalar lives in a private copy so zeroing it can be
/// observed through <see cref="IsZeroed"/> after the owner drops its reference.
/// </summary>
internal sealed class OwnedPrivateKey
{
    private readonly ECParameters _parameters;

    internal OwnedPrivateKey(ECParameters template) => _parameters = Clone(template);

    internal static ECParameters Clone(ECParameters source) => new()
    {
        Curve = source.Curve,
        D = source.D?.ToArray(),
        Q = new ECPoint { X = source.Q.X?.ToArray(), Y = source.Q.Y?.ToArray() }
    };

    internal ECParameters Parameters => IsZeroed
        ? throw new ContractException("invalid_key_material", "Local private key was already released.")
        : _parameters;

    internal bool IsZeroed => _parameters.D is { Length: 32 } d && d.All(b => b == 0);

    internal void Zero() { if (_parameters.D is { } d) CryptographicOperations.ZeroMemory(d); }
}

/// <summary>
/// Models the key store of ONE endpoint. It is built for a single local role and copies only that role's
/// temporary private keys plus the local identity public key; the remote side's private keys never enter it.
/// Every issued key is tracked so tests can prove that all issued scalars were zeroed.
/// </summary>
internal sealed class LocalKeyProvider : IDisposable
{
    private readonly byte[] _identityPublic;
    private readonly List<(ECParameters Pairing, ECParameters Session)> _attempts = [];
    private readonly List<OwnedPrivateKey> _issued = [];
    private int _pairingOrdinal, _sessionOrdinal;

    internal LocalKeyProvider(string localRole, IReadOnlyList<VectorKeys> attempts)
    {
        if (attempts.Count == 0) throw new InvalidDataException("at least one key attempt is required");
        bool initiator = localRole == "initiator";
        foreach (VectorKeys keys in attempts)
            _attempts.Add((
                OwnedPrivateKey.Clone(initiator ? keys.InitiatorEphemeral.Private : keys.ResponderEphemeral.Private),
                OwnedPrivateKey.Clone(initiator ? keys.SessionInitiatorEphemeral.Private : keys.SessionResponderEphemeral.Private)));
        VectorKeys first = attempts[0];
        _identityPublic = SecurityCrypto.ExportX963(initiator ? first.InitiatorIdentity.Public : first.ResponderIdentity.Public);
    }

    internal byte[] LocalIdentityPublicKey => _identityPublic.ToArray();
    internal int IssuedCount => _issued.Count;
    internal bool AllIssuedZeroed => _issued.All(k => k.IsZeroed);

    internal OwnedPrivateKey IssuePairingEphemeral() => Issue(_attempts, ref _pairingOrdinal, a => a.Pairing);
    internal OwnedPrivateKey IssueSessionEphemeral() => Issue(_attempts, ref _sessionOrdinal, a => a.Session);

    private OwnedPrivateKey Issue(List<(ECParameters Pairing, ECParameters Session)> attempts, ref int ordinal, Func<(ECParameters Pairing, ECParameters Session), ECParameters> select)
    {
        if (ordinal >= attempts.Count) throw new InvalidDataException("fixture starts more attempts than keyAttempts provides");
        var key = new OwnedPrivateKey(select(attempts[ordinal++]));
        _issued.Add(key);
        return key;
    }

    public void Dispose()
    {
        foreach (OwnedPrivateKey key in _issued) key.Zero();
        foreach ((ECParameters pairing, ECParameters session) in _attempts)
        {
            if (pairing.D is { } p) CryptographicOperations.ZeroMemory(p);
            if (session.D is { } s) CryptographicOperations.ZeroMemory(s);
        }
    }
}

internal sealed record FixtureWorld(VectorKeys Keys, VectorInputs Inputs);
