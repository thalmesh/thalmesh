using System.Security.Cryptography;

namespace Thalmesh.Identity.Keys;

/// <summary>A 16-byte key id, written as 32 lowercase hex characters where text is needed.</summary>
public readonly struct KeyId : IEquatable<KeyId>, IComparable<KeyId>
{
    /// <summary>The length of every key id in bytes.</summary>
    public const int Length = 16;

    /// <summary>Derivation context of signing-key ids (scope root, admin keys, identity keys).</summary>
    public const string IdentityContext = "thalmesh.v1.identity-key-id";

    /// <summary>Derivation context of epoch key ids.</summary>
    public const string EpochContext = "thalmesh.v1.epoch-key-id";

    private static readonly byte[] Zero = new byte[Length];

    private readonly byte[]? bytes;

    private KeyId(byte[] bytes)
    {
        this.bytes = bytes;
    }

    /// <summary>The id's bytes.</summary>
    public ReadOnlySpan<byte> Span => bytes ?? Zero;

    /// <summary>Converts a 16-byte wire key id; false for any other length.</summary>
    public static bool TryFromBytes(ReadOnlySpan<byte> value, out KeyId id)
    {
        if (value.Length != Length)
        {
            id = default;
            return false;
        }

        id = new KeyId(value.ToArray());
        return true;
    }

    /// <summary>Returns the first 16 bytes of SHA-256(context || 0x00 || pub).</summary>
    public static KeyId Derive(string context, ReadOnlySpan<byte> pub)
    {
        var input = new byte[context.Length + 1 + pub.Length];
        System.Text.Encoding.ASCII.GetBytes(context, input);
        pub.CopyTo(input.AsSpan(context.Length + 1));
        return new KeyId(SHA256.HashData(input).AsSpan(0, Length).ToArray());
    }

    /// <summary>The key id of a SEC1 signing public key.</summary>
    public static KeyId ForIdentityKey(ReadOnlySpan<byte> pub) => Derive(IdentityContext, pub);

    /// <summary>The epoch_key_id of a SEC1 epoch public key.</summary>
    public static KeyId ForEpochKey(ReadOnlySpan<byte> pub) => Derive(EpochContext, pub);

    /// <summary>Parses the 32-character lowercase hex form; upper case is refused.</summary>
    public static bool TryParse(string text, out KeyId id)
    {
        id = default;
        if (text.Length != 2 * Length)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (!(c is >= '0' and <= '9' || c is >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        id = new KeyId(Convert.FromHexString(text));
        return true;
    }

    /// <summary>A copy of the id's bytes.</summary>
    public byte[] ToBytes() => Span.ToArray();

    /// <inheritdoc />
    public bool Equals(KeyId other) => Span.SequenceEqual(other.Span);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is KeyId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var h = default(HashCode);
        h.AddBytes(Span);
        return h.ToHashCode();
    }

    /// <summary>Orders ids bytewise.</summary>
    public int CompareTo(KeyId other) => Span.SequenceCompareTo(other.Span);

    /// <summary>The lowercase hex form.</summary>
    public override string ToString() => Convert.ToHexStringLower(Span);

    /// <summary>Equality of two ids.</summary>
    public static bool operator ==(KeyId left, KeyId right) => left.Equals(right);

    /// <summary>Inequality of two ids.</summary>
    public static bool operator !=(KeyId left, KeyId right) => !left.Equals(right);
}
