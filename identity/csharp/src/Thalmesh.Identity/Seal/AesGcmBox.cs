using System.Security.Cryptography;

namespace Thalmesh.Identity.Seal;

/// <summary>AES-256-GCM with the ciphertext and the 16-byte tag in one buffer, as RFC 9180 and the envelope use it.</summary>
internal static class AesGcmBox
{
    private const int TagLength = 16;
    internal const int NonceLength = 12;

    internal static byte[] Seal(byte[] key, byte[] nonce, byte[] plaintext, byte[] aad)
    {
        var output = new byte[plaintext.Length + TagLength];
        using var gcm = new AesGcm(key, TagLength);
        gcm.Encrypt(nonce, plaintext, output.AsSpan(0, plaintext.Length), output.AsSpan(plaintext.Length), aad);
        return output;
    }

    /// <summary>Throws <see cref="CryptographicException"/> when the ciphertext does not open.</summary>
    internal static byte[] Open(byte[] key, byte[] nonce, byte[] ciphertext, byte[] aad)
    {
        if (ciphertext.Length < TagLength)
        {
            throw new CryptographicException("ciphertext too short");
        }

        var output = new byte[ciphertext.Length - TagLength];
        using var gcm = new AesGcm(key, TagLength);
        gcm.Decrypt(nonce, ciphertext.AsSpan(0, output.Length), ciphertext.AsSpan(output.Length), output, aad);
        return output;
    }
}
