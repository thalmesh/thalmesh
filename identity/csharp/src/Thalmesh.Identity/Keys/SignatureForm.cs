using System.Security.Cryptography;

namespace Thalmesh.Identity.Keys;

/// <summary>
/// Checks and normalises what an <see cref="IIdentitySigner"/> returns (SPEC.md section 1). A signer may be a
/// Secure Enclave or another platform key that gives high S about half the time, or DER instead of r||s;
/// every place that signs through the interface calls this.
/// </summary>
public static class SignatureForm
{
    /// <summary>
    /// Checks a 64-byte r||s with r and s in [1, n-1] and returns its low-S form; throws
    /// <see cref="CryptographicException"/> for anything else.
    /// </summary>
    public static byte[] Normalize(ReadOnlySpan<byte> signature)
    {
        if (!P256.IsWellFormedSignature(signature))
        {
            throw new CryptographicException("signature is not 64 bytes r||s in range");
        }

        return P256.LowS(signature);
    }

    /// <summary>Signs with <paramref name="signer"/> and returns the checked low-S signature.</summary>
    public static byte[] SignNormalized(IIdentitySigner signer, string context, ReadOnlySpan<byte> message)
    {
        return Normalize(signer.Sign(context, message));
    }
}
