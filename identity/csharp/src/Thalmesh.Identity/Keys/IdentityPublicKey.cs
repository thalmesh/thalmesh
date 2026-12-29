using System.Security.Cryptography;
using System.Text;

namespace Thalmesh.Identity.Keys;

/// <summary>A P-256 identity public key.</summary>
public sealed class IdentityPublicKey
{
    /// <summary>The length of an r||s signature on P-256.</summary>
    public const int SignatureLength = 64;

    private readonly byte[] raw;

    private IdentityPublicKey(byte[] raw)
    {
        this.raw = raw;
        KeyId = KeyId.ForIdentityKey(raw);
    }

    /// <summary>The key id.</summary>
    public KeyId KeyId { get; }

    /// <summary>Parses a 65-byte SEC1 uncompressed point and checks that it lies on P-256.</summary>
    public static bool TryParse(ReadOnlySpan<byte> sec1, out IdentityPublicKey key)
    {
        if (!P256.IsValidPoint(sec1))
        {
            key = null!;
            return false;
        }

        key = new IdentityPublicKey(sec1.ToArray());
        return true;
    }

    /// <summary>Parses a SEC1 point, throwing <see cref="ArgumentException"/> when it is not a P-256 point.</summary>
    public static IdentityPublicKey Parse(ReadOnlySpan<byte> sec1)
    {
        return TryParse(sec1, out var key) ? key : throw new ArgumentException("not a P-256 point", nameof(sec1));
    }

    /// <summary>The bytes a signature covers: context || 0x00 || message.</summary>
    public static byte[] SignatureInput(string context, ReadOnlySpan<byte> message)
    {
        var input = new byte[context.Length + 1 + message.Length];
        Encoding.ASCII.GetBytes(context, input);
        message.CopyTo(input.AsSpan(context.Length + 1));
        return input;
    }

    /// <summary>The SEC1 uncompressed form.</summary>
    public byte[] ToBytes() => (byte[])raw.Clone();

    /// <summary>True when <paramref name="other"/> is the same point (compared without copying).</summary>
    internal bool SameKey(IdentityPublicKey other) => ReferenceEquals(this, other) || raw.AsSpan().SequenceEqual(other.raw);

    /// <summary>Checks a 64-byte r||s signature over <see cref="SignatureInput"/>. High and low S are both accepted.</summary>
    public bool Verify(string context, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (!P256.IsWellFormedSignature(signature))
        {
            return false;
        }

        // (r, s) verifies exactly when (r, n - s) does, so checking the low form is equivalent
        // and does not depend on whether the platform accepts high S.
        var low = P256.LowS(signature);
        try
        {
            using var ecdsa = ECDsa.Create(P256.PublicParameters(raw));
            return ecdsa.VerifyData(SignatureInput(context, message), low, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
