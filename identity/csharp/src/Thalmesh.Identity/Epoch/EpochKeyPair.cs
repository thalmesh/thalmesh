using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Epoch;

/// <summary>One of the device's own epoch keys: an HPKE DHKEM(P-256) key pair.</summary>
public sealed class EpochKeyPair
{
    private readonly byte[] scalar;
    private readonly byte[] publicKey;

    private EpochKeyPair(byte[] scalar, byte[] publicKey, long createdAtUnixMs)
    {
        this.scalar = scalar;
        this.publicKey = publicKey;
        CreatedAtUnixMs = createdAtUnixMs;
        Id = KeyId.ForEpochKey(publicKey);
    }

    /// <summary>The epoch_key_id.</summary>
    public KeyId Id { get; }

    /// <summary>When the key was created, in unix milliseconds.</summary>
    public long CreatedAtUnixMs { get; }

    /// <summary>
    /// When this key's successor was published, in unix milliseconds; 0 while it is the newest. Deletion
    /// counts from here (contracts 1.3).
    /// </summary>
    public long SupersededAtUnixMs { get; internal set; }

    /// <summary>
    /// Makes a fresh key from the CSPRNG. Epoch keys are never derived from a long-lived secret: that
    /// would undo the forward secrecy.
    /// </summary>
    public static EpochKeyPair Generate(long nowUnixMs)
    {
        var (scalar, pub) = EcdhP256.Generate();
        return new EpochKeyPair(scalar, pub, nowUnixMs);
    }

    /// <summary>Rebuilds a key from its 32-byte private scalar (test vectors, and key files of other languages).</summary>
    public static EpochKeyPair FromScalar(ReadOnlySpan<byte> scalar, long createdAtUnixMs)
    {
        return new EpochKeyPair(scalar.ToArray(), EcdhP256.PublicFromScalar(scalar), createdAtUnixMs);
    }

    /// <summary>Parses a key file's PKCS#8 DER.</summary>
    public static EpochKeyPair FromPkcs8(ReadOnlySpan<byte> der, long createdAtUnixMs)
    {
        return FromScalar(EcdhP256.ScalarFromPkcs8(der), createdAtUnixMs);
    }

    /// <summary>The SEC1 public key.</summary>
    public byte[] PublicKey() => (byte[])publicKey.Clone();

    /// <summary>The 32-byte private scalar.</summary>
    public byte[] Scalar() => (byte[])scalar.Clone();

    /// <summary>Encodes the private key for its key file.</summary>
    public byte[] ToPkcs8() => EcdhP256.ToPkcs8(scalar);
}
