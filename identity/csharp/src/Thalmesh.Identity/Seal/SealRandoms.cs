using System.Security.Cryptography;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Seal;

/// <summary>
/// Every random input of Seal. Internal on purpose: resealing with the same randoms would reuse an
/// AES-GCM nonce under the same key. <see cref="EnvelopeSealer.Seal(SealInput)"/> draws fresh ones for each
/// envelope; only tests and the shared vectors, which fix them so that every language produces
/// byte-identical envelopes, use this type.
/// </summary>
/// <param name="ContentKey">32 bytes.</param>
/// <param name="Nonce">12 bytes.</param>
/// <param name="Ephemeral">One 32-byte P-256 scalar per recipient.</param>
internal sealed record SealRandoms(byte[] ContentKey, byte[] Nonce, IReadOnlyList<byte[]> Ephemeral)
{
    /// <summary>Zeroes the secret bytes: the content key and the ephemeral scalars.</summary>
    internal void Clear()
    {
        CryptographicOperations.ZeroMemory(ContentKey);
        foreach (var scalar in Ephemeral)
        {
            CryptographicOperations.ZeroMemory(scalar);
        }
    }

    /// <summary>Draws randoms for <paramref name="recipients"/> recipients from the CSPRNG.</summary>
    internal static SealRandoms Draw(int recipients)
    {
        var ephemeral = new List<byte[]>();
        for (var i = 0; i < recipients; i++)
        {
            ephemeral.Add(EcdhP256.Generate().Scalar);
        }

        return new SealRandoms(RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(AesGcmBox.NonceLength), ephemeral);
    }
}
