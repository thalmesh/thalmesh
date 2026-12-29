using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Thalmesh.Identity.Keys;

/// <summary>A software identity key.</summary>
public sealed class IdentityPrivateKey : IIdentitySigner, IDisposable
{
    private readonly ECDsa key;

    private IdentityPrivateKey(ECDsa key)
    {
        this.key = key;
        PublicKey = IdentityPublicKey.Parse(P256.ToSec1(key.ExportParameters(false).Q));
    }

    /// <inheritdoc />
    public IdentityPublicKey PublicKey { get; }

    /// <summary>Makes a new identity key from the CSPRNG.</summary>
    public static IdentityPrivateKey Generate() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>Builds a key from a 32-byte big-endian scalar.</summary>
    public static IdentityPrivateKey FromScalar(ReadOnlySpan<byte> scalar)
    {
        if (scalar.Length != P256.ScalarLength)
        {
            throw new ArgumentException("a P-256 scalar is 32 bytes", nameof(scalar));
        }

        var parameters = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = scalar.ToArray() };
        return new IdentityPrivateKey(ECDsa.Create(parameters));
    }

    /// <summary>Reads an identity key file written by <see cref="Save"/>.</summary>
    [UnsupportedOSPlatform("windows")]
    public static IdentityPrivateKey Load(string path)
    {
        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(KeyFile.Read(path), out _);
        try
        {
            P256.RequireCurve(ecdsa.ExportParameters(false).Curve);
            return new IdentityPrivateKey(ecdsa);
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
    }

    /// <summary>The 32-byte scalar, for storage in the device's key store.</summary>
    public byte[] ToScalar() => key.ExportParameters(true).D!;

    /// <summary>Writes the key to <paramref name="path"/> as a PKCS#8 PEM file.</summary>
    [UnsupportedOSPlatform("windows")]
    public void Save(string path) => KeyFile.Write(path, key.ExportPkcs8PrivateKey());

    /// <summary>Signs and returns the low-S form; verifiers accept both.</summary>
    public byte[] Sign(string context, ReadOnlySpan<byte> message)
    {
        var signature = key.SignData(IdentityPublicKey.SignatureInput(context, message), HashAlgorithmName.SHA256);
        return P256.LowS(signature);
    }

    /// <inheritdoc />
    public void Dispose() => key.Dispose();
}
