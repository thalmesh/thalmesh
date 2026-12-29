using System.Security.Cryptography;

namespace Thalmesh.Identity.Keys;

/// <summary>P-256 Diffie-Hellman on raw scalars and SEC1 points, the form the wire and the vectors use.</summary>
internal static class EcdhP256
{
    /// <summary>Draws a key pair from the CSPRNG; returns the 32-byte scalar and the SEC1 public key.</summary>
    internal static (byte[] Scalar, byte[] Public) Generate()
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdh.ExportParameters(true);
        return (p.D!, P256.ToSec1(p.Q));
    }

    /// <summary>The SEC1 public key of a 32-byte scalar.</summary>
    internal static byte[] PublicFromScalar(ReadOnlySpan<byte> scalar)
    {
        using var ecdh = Import(scalar);
        return P256.ToSec1(ecdh.ExportParameters(false).Q);
    }

    /// <summary>The x coordinate of scalar * peer, the ECDH shared secret of RFC 9180 section 7.1.</summary>
    internal static byte[] Agree(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> peerSec1)
    {
        if (!P256.IsValidPoint(peerSec1))
        {
            throw new CryptographicException("peer key is not a P-256 point");
        }

        using var ecdh = Import(scalar);
        using var peer = ECDiffieHellman.Create(P256.PublicParameters(peerSec1));
        return ecdh.DeriveRawSecretAgreement(peer.PublicKey);
    }

    /// <summary>Encodes a scalar as PKCS#8 DER.</summary>
    internal static byte[] ToPkcs8(ReadOnlySpan<byte> scalar)
    {
        using var ecdh = Import(scalar);
        return ecdh.ExportPkcs8PrivateKey();
    }

    /// <summary>Reads the 32-byte scalar out of a PKCS#8 DER P-256 key.</summary>
    internal static byte[] ScalarFromPkcs8(ReadOnlySpan<byte> der)
    {
        using var ecdh = ECDiffieHellman.Create();
        ecdh.ImportPkcs8PrivateKey(der, out _);
        var p = ecdh.ExportParameters(true);
        P256.RequireCurve(p.Curve);
        if (p.D is null || p.D.Length != P256.ScalarLength)
        {
            throw new CryptographicException("not a P-256 key");
        }

        return p.D;
    }

    private static ECDiffieHellman Import(ReadOnlySpan<byte> scalar)
    {
        if (scalar.Length != P256.ScalarLength)
        {
            throw new ArgumentException("a P-256 scalar is 32 bytes", nameof(scalar));
        }

        return ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = scalar.ToArray() });
    }
}
