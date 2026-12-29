using System.Numerics;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Tests;

/// <summary>A signer that returns the high-S form of every signature, as a Secure Enclave does about half the time.</summary>
internal sealed class HighSSigner(IdentityPrivateKey inner) : IIdentitySigner
{
    private static readonly BigInteger Order = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);

    public IdentityPublicKey PublicKey => inner.PublicKey;

    public byte[] Sign(string context, ReadOnlySpan<byte> message)
    {
        var signature = inner.Sign(context, message);
        var s = Order - new BigInteger(signature.AsSpan(32), isUnsigned: true, isBigEndian: true);
        var raw = s.ToByteArray(isUnsigned: true, isBigEndian: true);
        Array.Clear(signature, 32, 32);
        raw.CopyTo(signature, 64 - raw.Length);
        return signature;
    }
}
