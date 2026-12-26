using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ClipShelf.SyncTransport;

public sealed class DeviceIdentity : IDisposable
{
    public Guid DeviceId { get; }
    public X509Certificate2 Certificate { get; }
    public string Fingerprint => FingerprintOf(Certificate);
    private readonly ECDsa key;

    internal DeviceIdentity(Guid deviceId, bool allowCreate)
    {
        DeviceId = deviceId;
        string keyName = "ClipShelf.SyncTransport.v1." + deviceId.ToString("D");
        if (!allowCreate && !CngKey.Exists(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider))
            throw new AuthenticationFailure("Persisted identity key is missing; restore it or use a new state directory.");
        using CngKey cng = CngKey.Exists(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider)
            ? CngKey.Open(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider)
            : CngKey.Create(CngAlgorithm.ECDsaP256, keyName, new CngKeyCreationParameters
            {
                Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                ExportPolicy = CngExportPolicies.None,
                KeyUsage = CngKeyUsages.Signing
            });
        key = new ECDsaCng(cng);
        var request = new CertificateRequest("CN=ClipShelf", key, HashAlgorithmName.SHA256);
        Certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
    }

    public static string FingerprintOf(X509Certificate2 certificate)
    {
        using ECDsa? publicKey = certificate.GetECDsaPublicKey();
        if (publicKey is null || publicKey.KeySize != 256 || publicKey.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new AuthenticationFailure("Peer must use ECDSA P-256.");
        return Convert.ToHexString(SHA256.HashData(publicKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
    }

    public void Dispose() { Certificate.Dispose(); key.Dispose(); }
}

public sealed class AuthenticationFailure(string message) : IOException(message);

public static class PairingMath
{
    public static string Commitment(ReadOnlySpan<byte> nonce)
    {
        if (nonce.Length != 32) throw new ArgumentException("Nonce must have 32 bytes.");
        return Hex(SHA256.HashData(nonce));
    }

    public static (string Digest, string Code) Compute(string fpI, string fpR, Guid idI, Guid idR, byte[] nonceI, byte[] nonceR)
    {
        if (idI == Guid.Empty || idR == Guid.Empty || idI == idR || nonceI.Length != 32 || nonceR.Length != 32)
            throw new ArgumentException("Invalid pairing input.");
        using var input = new MemoryStream();
        input.Write(Encoding.ASCII.GetBytes("ClipShelf-Pair-v1\0"));
        input.Write(ParseHex(fpI)); input.Write(ParseHex(fpR));
        input.Write(Encoding.ASCII.GetBytes(idI.ToString("D"))); input.Write(Encoding.ASCII.GetBytes(idR.ToString("D")));
        input.Write(nonceI); input.Write(nonceR);
        byte[] digest = SHA256.HashData(input.ToArray());
        uint number = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(digest);
        return (Hex(digest), (number % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    internal static byte[] ParseHex(string value)
    {
        if (value.Length != 64 || value.Any(c => !"0123456789abcdef".Contains(c))) throw new AuthenticationFailure("Invalid hex value.");
        return Convert.FromHexString(value);
    }
}
