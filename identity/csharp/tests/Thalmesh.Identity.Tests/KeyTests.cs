using System.Numerics;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Tests;

public class KeyTests
{
    private static readonly BigInteger Order = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);

    [Fact]
    public void SignaturesAreLowSAndVerify()
    {
        using var key = IdentityPrivateKey.Generate();
        byte[] message = [1, 2, 3];
        for (var i = 0; i < 20; i++)
        {
            var signature = key.Sign("thalmesh.v1.SignedBody", message);
            var s = new BigInteger(signature.AsSpan(32), isUnsigned: true, isBigEndian: true);
            Assert.True(s <= Order >> 1);
            Assert.True(key.PublicKey.Verify("thalmesh.v1.SignedBody", message, signature));
            Assert.False(key.PublicKey.Verify("thalmesh.v1.RosterRecord", message, signature));
        }
    }

    [Fact]
    public void OffCurvePointsAndBadSignaturesAreRefused()
    {
        using var key = IdentityPrivateKey.Generate();
        var point = key.PublicKey.ToBytes();
        point[64] ^= 1;
        Assert.False(IdentityPublicKey.TryParse(point, out _));
        Assert.False(IdentityPublicKey.TryParse(point.AsSpan(0, 64), out _));
        Assert.False(key.PublicKey.Verify("c", [], new byte[64]));
        Assert.False(key.PublicKey.Verify("c", [], new byte[10]));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void KeyFileRoundTripsWithMode0600()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thalmesh-id-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "keys", "identity.key");
            using var key = IdentityPrivateKey.Generate();
            key.Save(path);
            using var loaded = IdentityPrivateKey.Load(path);
            Assert.Equal(key.PublicKey.ToBytes(), loaded.PublicKey.ToBytes());
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.StartsWith("-----BEGIN PRIVATE KEY-----", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void KeyFilesOfAnotherCurveAreRefusedByTheirOid()
    {
        using var p384 = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP384);
        var der = p384.ExportPkcs8PrivateKey();
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => EpochKeyPair.FromPkcs8(der, 1));

        var dir = Path.Combine(Path.GetTempPath(), "thalmesh-id-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "identity.key");
            KeyFile.Write(path, der);
            Assert.Throws<System.Security.Cryptography.CryptographicException>(() => IdentityPrivateKey.Load(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        var epoch = EpochKeyPair.Generate(1);
        Assert.Equal(epoch.Id, EpochKeyPair.FromPkcs8(epoch.ToPkcs8(), 1).Id);
        Assert.Throws<ArgumentException>(() => EpochKeyPair.FromScalar(new byte[31], 1));
        Assert.Throws<ArgumentException>(() => IdentityPrivateKey.FromScalar(new byte[33]));
    }

    [Fact]
    public void KeyIdsAreHexAndParseOnlyLowerCase()
    {
        using var key = IdentityPrivateKey.Generate();
        var text = key.PublicKey.KeyId.ToString();
        Assert.Equal(32, text.Length);
        Assert.True(KeyId.TryParse(text, out var id));
        Assert.Equal(key.PublicKey.KeyId, id);
        Assert.False(KeyId.TryParse(text.ToUpperInvariant() + "x", out _));
        Assert.False(KeyId.TryParse("ABCDEFABCDEFABCDEFABCDEFABCDEFAB", out _));
    }

    [Fact]
    public void NormalizeGivesLowSAndRefusesWhatIsNotRS()
    {
        var order = Order.ToByteArray(isUnsigned: true, isBigEndian: true);
        var one = new byte[32];
        one[31] = 1;
        var signature = new byte[64];
        one.CopyTo(signature, 0);
        (Order - 1).ToByteArray(isUnsigned: true, isBigEndian: true).CopyTo(signature, 32);
        var normalized = SignatureForm.Normalize(signature);
        Assert.Equal(one, normalized[32..]);

        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => SignatureForm.Normalize(new byte[63]));
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => SignatureForm.Normalize(new byte[64]));
        var rOutOfRange = (byte[])signature.Clone();
        order.CopyTo(rOutOfRange, 0);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => SignatureForm.Normalize(rOutOfRange));
        var sOutOfRange = (byte[])signature.Clone();
        order.CopyTo(sOutOfRange, 32);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => SignatureForm.Normalize(sOutOfRange));
    }

    [Fact]
    public void VerifyRejectsRAndSOutOfRange()
    {
        using var key = IdentityPrivateKey.Generate();
        var signature = key.Sign("c", [1]);
        var bad = (byte[])signature.Clone();
        Order.ToByteArray(isUnsigned: true, isBigEndian: true).CopyTo(bad, 32);
        Assert.False(key.PublicKey.Verify("c", [1], bad));
        Assert.True(key.PublicKey.Verify("c", [1], signature));
    }
}
