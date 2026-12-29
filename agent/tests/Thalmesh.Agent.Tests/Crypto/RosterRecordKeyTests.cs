using System.Security.Cryptography;
using Thalmesh.Agent.Crypto;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>Storage key formats of the roster copy (contracts 3.3): hash suffixes are the first 16 bytes of SHA-256, as 32 hex digits.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterRecordKeyTests : IDisposable
{
    private readonly RealScope scope = new(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, 1_800_000_000_000);

    public void Dispose() => scope.Dispose();

    [Fact]
    public void ARevocationKey_IsKeySignerAndThe32HexDigitsOfItsRecordHash()
    {
        var revocation = scope.Revocation("a", scope.IdentityOf("node-b"), "node-b");

        var expected = "revoked." + Convert.ToHexStringLower(scope.IdentityOf("node-b").Span) + "." + Convert.ToHexStringLower(scope.AdminA.Span)
            + "." + Convert.ToHexStringLower(SHA256.HashData(revocation.Record.Span))[..32];
        Assert.Equal(expected, RosterRecordKey.Of(revocation));
    }

    [Fact]
    public void AClaimKey_IsHostSignerAndRole()
    {
        var prefix = "claim.node-a." + Convert.ToHexStringLower(scope.AdminA.Span) + ".";
        Assert.Equal(prefix + "dispatcher", RosterRecordKey.Of(scope.Claim("a", "node-a", "dispatcher", 1)));
        Assert.Equal(prefix + "-", RosterRecordKey.Of(scope.Claim("a", "node-a", string.Empty, 1)));
        Assert.Null(RosterRecordKey.Of(scope.Claim("a", "node-a", "-", 1)));
        Assert.Null(RosterRecordKey.Of(scope.Claim("a", "node-a", "Not A Role", 1)));
        Assert.Null(RosterRecordKey.Of(scope.Claim("a", "Not A Node", "dispatcher", 1)));
        Assert.Null(RosterRecordKey.Of(scope.Claim("a", "node-a", "dispatcher", 0)));
    }

    [Fact]
    public void EveryOtherKey_EndsInTheFirst16BytesOfTheSignedPartsHash()
    {
        foreach (var record in scope.Records.Where(r => r.Type != Thalmesh.Messaging.V1.RecordType.Revocation))
        {
            var input = new byte[1 + record.Record.Length + record.Signature.KeyId.Length];
            input[0] = (byte)record.Type;
            record.Record.Span.CopyTo(input.AsSpan(1));
            record.Signature.KeyId.Span.CopyTo(input.AsSpan(1 + record.Record.Length));

            Assert.EndsWith("." + Convert.ToHexStringLower(SHA256.HashData(input))[..32], RosterRecordKey.Of(record));
        }
    }
}
