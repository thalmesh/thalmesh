using System.Numerics;
using System.Security.Cryptography;

namespace Thalmesh.Identity.Keys;

/// <summary>P-256 curve constants and the point and signature checks the platform does not do for us.</summary>
internal static class P256
{
    internal const int ScalarLength = 32;
    internal const int PointLength = 65;

    private static readonly BigInteger Prime = Parse("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
    private static readonly BigInteger B = Parse("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B");
    private static readonly BigInteger Order = Parse("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551");

    private const string CurveOid = "1.2.840.10045.3.1.7";

    /// <summary>Throws <see cref="CryptographicException"/> unless <paramref name="curve"/> is the named curve nistP256 (by OID, not by key size).</summary>
    internal static void RequireCurve(ECCurve curve)
    {
        if (!curve.IsNamed || curve.Oid?.Value != CurveOid)
        {
            throw new CryptographicException("not a P-256 key");
        }
    }

    /// <summary>True for a 65-byte SEC1 uncompressed point that lies on the curve.</summary>
    internal static bool IsValidPoint(ReadOnlySpan<byte> sec1)
    {
        if (sec1.Length != PointLength || sec1[0] != 4)
        {
            return false;
        }

        var x = new BigInteger(sec1.Slice(1, ScalarLength), isUnsigned: true, isBigEndian: true);
        var y = new BigInteger(sec1.Slice(1 + ScalarLength, ScalarLength), isUnsigned: true, isBigEndian: true);
        if (x >= Prime || y >= Prime)
        {
            return false;
        }

        var rhs = (x * x * x - 3 * x + B) % Prime;
        return (y * y - rhs) % Prime == 0;
    }

    /// <summary>Converts a SEC1 point to ECParameters; the caller has checked IsValidPoint.</summary>
    internal static ECParameters PublicParameters(ReadOnlySpan<byte> sec1) => new()
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint
        {
            X = sec1.Slice(1, ScalarLength).ToArray(),
            Y = sec1.Slice(1 + ScalarLength, ScalarLength).ToArray(),
        },
    };

    /// <summary>Encodes a point as 65-byte SEC1 uncompressed.</summary>
    internal static byte[] ToSec1(ECPoint q)
    {
        var output = new byte[PointLength];
        output[0] = 4;
        q.X!.CopyTo(output, 1);
        q.Y!.CopyTo(output, 1 + ScalarLength);
        return output;
    }

    /// <summary>True when r and s of a 64-byte r||s signature are both in [1, n-1].</summary>
    internal static bool IsWellFormedSignature(ReadOnlySpan<byte> signature)
    {
        if (signature.Length != 2 * ScalarLength)
        {
            return false;
        }

        var r = new BigInteger(signature[..ScalarLength], isUnsigned: true, isBigEndian: true);
        var s = new BigInteger(signature[ScalarLength..], isUnsigned: true, isBigEndian: true);
        return r > 0 && r < Order && s > 0 && s < Order;
    }

    /// <summary>Returns a 64-byte r||s signature with s replaced by n - s when s is above n/2.</summary>
    internal static byte[] LowS(ReadOnlySpan<byte> signature)
    {
        var output = signature.ToArray();
        var s = new BigInteger(output.AsSpan(ScalarLength), isUnsigned: true, isBigEndian: true);
        if (s > Order >> 1)
        {
            var raw = (Order - s).ToByteArray(isUnsigned: true, isBigEndian: true);
            var target = output.AsSpan(ScalarLength);
            target.Clear();
            raw.CopyTo(target[(ScalarLength - raw.Length)..]);
        }

        return output;
    }

    private static BigInteger Parse(string hex) => BigInteger.Parse("0" + hex, System.Globalization.NumberStyles.HexNumber);
}
