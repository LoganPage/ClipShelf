using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SyncSecurityContract;

internal static class SecurityCrypto
{
    internal const ushort SecurityVersion = 1;
    internal const ushort SyncVersion = 1;
    internal const int PublicKeySize = 65;
    internal const int SignatureSize = 64;
    internal const int NonceSize = 32;
    internal const int AesNonceSize = 12;
    internal const int GcmTagSize = 16;

    internal static string B64(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] FromB64(string value)
    {
        string padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }

    internal static byte[] ExportX963(ECParameters parameters)
    {
        if (parameters.Q.X is not { Length: 32 } x || parameters.Q.Y is not { Length: 32 } y)
            throw new CryptographicException("invalid_public_key");
        byte[] result = new byte[PublicKeySize];
        result[0] = 4;
        x.CopyTo(result, 1);
        y.CopyTo(result, 33);
        return result;
    }

    internal static ECParameters PublicParameters(ReadOnlySpan<byte> x963)
    {
        if (x963.Length != PublicKeySize || x963[0] != 4)
            throw new CryptographicException("invalid_public_key");
        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = x963.Slice(1, 32).ToArray(), Y = x963.Slice(33, 32).ToArray() }
        };
    }

    internal static byte[] Sign(ECParameters privateParameters, ReadOnlySpan<byte> transcript)
    {
        using ECDsa signer = ECDsa.Create(privateParameters);
        return signer.SignData(transcript, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    internal static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> transcript, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SignatureSize) return false;
        using ECDsa verifier = ECDsa.Create(PublicParameters(publicKey));
        return verifier.VerifyData(transcript, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    internal static byte[] SharedSecret(ECParameters own, ReadOnlySpan<byte> peerX963)
    {
        using ECDiffieHellman local = ECDiffieHellman.Create(own);
        using ECDiffieHellman peer = ECDiffieHellman.Create(PublicParameters(peerX963));
        byte[] secret = local.DeriveRawSecretAgreement(peer.PublicKey);
        if (secret.Length != 32) throw new CryptographicException("invalid_key_material");
        return secret;
    }

    internal static byte[] Transcript(string label, params (ushort Tag, byte[] Value)[] fields)
    {
        using var stream = new MemoryStream();
        WriteLengthPrefixed(stream, Encoding.ASCII.GetBytes(label));
        Span<byte> u16 = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(u16, checked((ushort)fields.Length));
        stream.Write(u16);
        foreach ((ushort tag, byte[] value) in fields.OrderBy(f => f.Tag))
        {
            BinaryPrimitives.WriteUInt16BigEndian(u16, tag);
            stream.Write(u16);
            WriteLengthPrefixed(stream, value);
        }
        return stream.ToArray();
    }

    internal static byte[] PairingTranscript(VectorKeys keys, VectorInputs input) => Transcript(
        "ClipShelf pairing transcript v1",
        (1, U16(SecurityVersion)), (2, U16(SyncVersion)), (3, input.PairingId),
        (4, GuidBytes(input.InitiatorDeviceId)), (5, GuidBytes(input.ResponderDeviceId)),
        (6, new byte[] { 1 }), (7, new byte[] { 2 }),
        (8, ExportX963(keys.InitiatorIdentity.Public)), (9, ExportX963(keys.ResponderIdentity.Public)),
        (10, ExportX963(keys.InitiatorEphemeral.Public)), (11, ExportX963(keys.ResponderEphemeral.Public)),
        (12, input.InitiatorNonce), (13, input.ResponderNonce));

    internal static byte[] SessionTranscript(VectorKeys keys, VectorInputs input) => Transcript(
        "ClipShelf session transcript v1",
        (1, U16(SecurityVersion)), (2, U16(SyncVersion)), (3, input.SessionHandshakeId),
        (4, GuidBytes(input.InitiatorDeviceId)), (5, GuidBytes(input.ResponderDeviceId)),
        (6, new byte[] { 1 }), (7, new byte[] { 2 }),
        (8, ExportX963(keys.InitiatorIdentity.Public)), (9, ExportX963(keys.ResponderIdentity.Public)),
        (10, ExportX963(keys.SessionInitiatorEphemeral.Public)), (11, ExportX963(keys.SessionResponderEphemeral.Public)),
        (12, input.SessionInitiatorNonce), (13, input.SessionResponderNonce));

    internal static DerivedPairing DerivePairing(ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> transcriptHash)
    {
        byte[] saltInput = Transcript("ClipShelf pairing salt v1", (1, transcriptHash.ToArray()));
        byte[] salt = SHA256.HashData(saltInput);
        byte[] prk = HkdfExtract(sharedSecret, salt);
        try
        {
            byte[] sasBytes = HkdfExpand(prk, Transcript("ClipShelf pairing SAS v1", (1, transcriptHash.ToArray())), 4);
            byte[] confirmI = HkdfExpand(prk, Transcript("ClipShelf pairing confirm initiator v1", (1, transcriptHash.ToArray())), 32);
            byte[] confirmR = HkdfExpand(prk, Transcript("ClipShelf pairing confirm responder v1", (1, transcriptHash.ToArray())), 32);
            uint bits = BinaryPrimitives.ReadUInt32BigEndian(sasBytes) >> 2;
            const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
            Span<char> chars = stackalloc char[6];
            for (int i = 5; i >= 0; i--) { chars[i] = alphabet[(int)(bits & 31)]; bits >>= 5; }
            CryptographicOperations.ZeroMemory(sasBytes);
            return new DerivedPairing(new string(chars), confirmI, confirmR);
        }
        finally { CryptographicOperations.ZeroMemory(prk); }
    }

    internal static byte[] ConfirmationMac(ReadOnlySpan<byte> confirmationKey, ReadOnlySpan<byte> pairingId,
        ReadOnlySpan<byte> transcriptHash, byte role)
    {
        if (pairingId.Length != 16 || transcriptHash.Length != 32 || role is < 1 or > 2)
            throw new CryptographicException("invalid_message");
        byte[] confirmation = Transcript("ClipShelf pairing confirmation v1",
            (1, pairingId.ToArray()), (2, transcriptHash.ToArray()), (3, new[] { role }), (4, new byte[] { 1 }));
        using var hmac = new HMACSHA256(confirmationKey.ToArray());
        return hmac.ComputeHash(confirmation);
    }

    internal static DerivedSession DeriveSession(ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> transcriptHash)
    {
        byte[] salt = SHA256.HashData(Transcript("ClipShelf session salt v1", (1, transcriptHash.ToArray())));
        byte[] prk = HkdfExtract(sharedSecret, salt);
        try
        {
            return new DerivedSession(
                HkdfExpand(prk, Transcript("ClipShelf session id v1", (1, transcriptHash.ToArray())), 16),
                HkdfExpand(prk, Transcript("ClipShelf key initiator-to-responder v1", (1, transcriptHash.ToArray())), 32),
                HkdfExpand(prk, Transcript("ClipShelf key responder-to-initiator v1", (1, transcriptHash.ToArray())), 32),
                HkdfExpand(prk, Transcript("ClipShelf nonce initiator-to-responder v1", (1, transcriptHash.ToArray())), 4),
                HkdfExpand(prk, Transcript("ClipShelf nonce responder-to-initiator v1", (1, transcriptHash.ToArray())), 4));
        }
        finally { CryptographicOperations.ZeroMemory(prk); }
    }

    internal static byte[] Nonce(ReadOnlySpan<byte> prefix, ulong counter)
    {
        if (prefix.Length != 4 || counter == 0 || counter == ulong.MaxValue)
            throw new CryptographicException("counter_overflow");
        byte[] nonce = new byte[AesNonceSize];
        prefix.CopyTo(nonce);
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    internal static byte[] Aad(ReadOnlySpan<byte> sessionId, byte direction, ulong counter, string messageType, int plaintextLength)
    {
        if (sessionId.Length != 16 || direction is < 1 or > 2 || counter == 0 || counter == ulong.MaxValue)
            throw new CryptographicException("invalid_session");
        return Transcript("ClipShelf secure frame AAD v1",
            (1, U16(SecurityVersion)), (2, U16(SyncVersion)), (3, sessionId.ToArray()),
            (4, new byte[] { direction }), (5, U64(counter)),
            (6, Encoding.ASCII.GetBytes(messageType)), (7, U32(checked((uint)plaintextLength))));
    }

    internal static CipherResult Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> sessionId,
        byte direction, ulong counter, string messageType, ReadOnlySpan<byte> plaintext)
    {
        byte[] nonce = Nonce(prefix, counter);
        byte[] aad = Aad(sessionId, direction, counter, messageType, plaintext.Length);
        byte[] ciphertext = new byte[plaintext.Length];
        byte[] tag = new byte[GcmTagSize];
        using var aes = new AesGcm(key, GcmTagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        return new CipherResult(nonce, aad, ciphertext, tag);
    }

    internal static byte[] Decrypt(ReadOnlySpan<byte> key, CipherResult cipher)
    {
        byte[] plaintext = new byte[cipher.Ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, GcmTagSize);
            aes.Decrypt(cipher.Nonce, cipher.Ciphertext, cipher.Tag, plaintext, cipher.Aad);
            return plaintext;
        }
        catch { CryptographicOperations.ZeroMemory(plaintext); throw; }
    }

    internal static byte[] HkdfExtract(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt)
    {
        byte[] prk = new byte[32];
        HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt, prk);
        return prk;
    }

    internal static byte[] HkdfExpand(ReadOnlySpan<byte> prk, ReadOnlySpan<byte> info, int length)
    {
        byte[] output = new byte[length];
        HKDF.Expand(HashAlgorithmName.SHA256, prk, output, info);
        return output;
    }

    internal static byte[] GuidBytes(Guid value)
    {
        string hex = value.ToString("N");
        return Convert.FromHexString(hex);
    }
    internal static byte[] U16(ushort value) { byte[] b = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, value); return b; }
    internal static byte[] U32(uint value) { byte[] b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, value); return b; }
    internal static byte[] U64(ulong value) { byte[] b = new byte[8]; BinaryPrimitives.WriteUInt64BigEndian(b, value); return b; }
    private static void WriteLengthPrefixed(Stream stream, ReadOnlySpan<byte> value)
    {
        Span<byte> length = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)value.Length));
        stream.Write(length); stream.Write(value);
    }
}

internal sealed record DerivedPairing(string Sas, byte[] InitiatorConfirmationKey, byte[] ResponderConfirmationKey);
internal sealed record DerivedSession(byte[] SessionId, byte[] InitiatorToResponderKey, byte[] ResponderToInitiatorKey,
    byte[] InitiatorToResponderNoncePrefix, byte[] ResponderToInitiatorNoncePrefix);
internal sealed record CipherResult(byte[] Nonce, byte[] Aad, byte[] Ciphertext, byte[] Tag);

internal sealed record KeyMaterial(ECParameters Private, ECParameters Public);
internal sealed record VectorKeys(KeyMaterial InitiatorIdentity, KeyMaterial ResponderIdentity,
    KeyMaterial InitiatorEphemeral, KeyMaterial ResponderEphemeral,
    KeyMaterial SessionInitiatorEphemeral, KeyMaterial SessionResponderEphemeral);
internal sealed record VectorInputs(Guid InitiatorDeviceId, Guid ResponderDeviceId, byte[] PairingId,
    byte[] InitiatorNonce, byte[] ResponderNonce, byte[] SessionHandshakeId,
    byte[] SessionInitiatorNonce, byte[] SessionResponderNonce);
