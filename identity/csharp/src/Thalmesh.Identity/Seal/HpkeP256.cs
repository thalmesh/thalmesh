using System.Security.Cryptography;
using System.Text;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Seal;

/// <summary>
/// RFC 9180 base mode, single shot, for suite DHKEM(P-256, HKDF-SHA256) / HKDF-SHA256 / AES-256-GCM. It is
/// written out because the sender's ephemeral key must be an input: the shared vectors require byte-identical
/// envelopes from the same randoms, and neither Go's crypto/hpke nor CryptoKit lets the caller choose it.
/// </summary>
internal static class HpkeP256
{
    private static readonly byte[] KemSuite = [.. "KEM"u8, 0x00, 0x10];
    private static readonly byte[] HpkeSuite = [.. "HPKE"u8, 0x00, 0x10, 0x00, 0x01, 0x00, 0x02];

    /// <summary>Encapsulates to <paramref name="pkR"/> with the ephemeral scalar and seals with sequence number 0.</summary>
    internal static (byte[] Enc, byte[] Ciphertext) Seal(byte[] pkR, byte[] skE, byte[] info, byte[] aad, byte[] plaintext)
    {
        var enc = EcdhP256.PublicFromScalar(skE);
        var (key, nonce) = KeySchedule(EcdhP256.Agree(skE, pkR), [.. enc, .. pkR], info);
        try
        {
            return (enc, AesGcmBox.Seal(key, nonce, plaintext, aad));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(nonce);
        }
    }

    /// <summary>Decapsulates with the receiver's scalar and opens sequence number 0; throws <see cref="CryptographicException"/>.</summary>
    internal static byte[] Open(byte[] enc, byte[] skR, byte[] info, byte[] aad, byte[] ciphertext)
    {
        var pkR = EcdhP256.PublicFromScalar(skR);
        var (key, nonce) = KeySchedule(EcdhP256.Agree(skR, enc), [.. enc, .. pkR], info);
        try
        {
            return AesGcmBox.Open(key, nonce, ciphertext, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(nonce);
        }
    }

    private static (byte[] Key, byte[] Nonce) KeySchedule(byte[] dh, byte[] kemContext, byte[] info)
    {
        var eaePrk = LabeledExtract(KemSuite, [], "eae_prk", dh);
        CryptographicOperations.ZeroMemory(dh);
        var shared = LabeledExpand(KemSuite, eaePrk, "shared_secret", kemContext, 32);
        CryptographicOperations.ZeroMemory(eaePrk);
        var pskIdHash = LabeledExtract(HpkeSuite, [], "psk_id_hash", []);
        var infoHash = LabeledExtract(HpkeSuite, [], "info_hash", info);
        byte[] context = [0x00, .. pskIdHash, .. infoHash]; // mode_base
        var secret = LabeledExtract(HpkeSuite, shared, "secret", []);
        CryptographicOperations.ZeroMemory(shared);
        var key = LabeledExpand(HpkeSuite, secret, "key", context, 32);
        var nonce = LabeledExpand(HpkeSuite, secret, "base_nonce", context, 12);
        CryptographicOperations.ZeroMemory(secret);
        return (key, nonce);
    }

    private static byte[] LabeledExtract(byte[] suite, byte[] salt, string label, byte[] ikm)
    {
        byte[] labeled = [.. "HPKE-v1"u8, .. suite, .. Encoding.ASCII.GetBytes(label), .. ikm];
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, labeled, salt);
        CryptographicOperations.ZeroMemory(labeled);
        return prk;
    }

    private static byte[] LabeledExpand(byte[] suite, byte[] prk, string label, byte[] info, int length)
    {
        byte[] labeled = [(byte)(length >> 8), (byte)length, .. "HPKE-v1"u8, .. suite, .. Encoding.ASCII.GetBytes(label), .. info];
        return HKDF.Expand(HashAlgorithmName.SHA256, prk, length, labeled);
    }
}
