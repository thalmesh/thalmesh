using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// The bounds per signer on the roster copy (contracts 3.3): a key with a stored root revocation can make the copy
/// keep nothing (refused, and what it signed before is purged); an admin key may make it keep at most 1024
/// NodeRecords, 1024 RevocationRecords and 1024 SchedulerClaims (signer_cap); the root has no cap.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class SignerBoundTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly MemoryKvBucket bucket = new("ROSTER");
    private readonly List<string> warnings = [];
    private readonly RosterCopy copy;

    public SignerBoundTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, clock.GetUtcNow().ToUnixTimeMilliseconds());
        copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket }, clock, warnings.Add);
    }

    public void Dispose() => scope.Dispose();

    [Fact]
    public async Task ARootRevokedAdmin_SignsNothingNew_AndWhatItSignedIsPurged()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var before = await copy.OfferAsync(RealScope.Scope, [scope.Revocation("a", scope.IdentityOf("node-b"), "node-b")]);
        Assert.Equal(1, before);

        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.AdminA, string.Empty)]);

        Assert.DoesNotContain(copy.Records(RealScope.Scope), r => SignedBy(r, scope.AdminA));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.Revocation("a", scope.IdentityOf("node-a"), "node-a")]));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.NodeRecordBy("a", "node-b", 3_000)]));
    }

    [Fact]
    public async Task ARootRevokedNodeKey_SignsNoEpochRecord()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-b"), "node-b")]);

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.NewEpochRecord("node-b", now)]));
        Assert.DoesNotContain(copy.Records(RealScope.Scope), r => SignedBy(r, scope.IdentityOf("node-b")));
    }

    [Fact]
    public async Task AnAdminKey_IsCappedPerType_AndTheRefusalsAreCounted()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var held = copy.Records(RealScope.Scope).Count(r => r.Type == RecordType.Revocation && SignedBy(r, scope.AdminB));

        var stored = await copy.OfferAsync(RealScope.Scope, Revocations("b", SignerCap.PerType + 1 - held));

        Assert.Equal(SignerCap.PerType - held, stored);
        Assert.Equal(1, copy.SignerCapRefusals);
        Assert.Contains("admin key " + scope.AdminB, Assert.Single(warnings), StringComparison.Ordinal);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.NodeRecordBy("b", "node-b", 3_000)]));
    }

    [Fact]
    public async Task TheRoot_IsNotCapped()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);

        Assert.Equal(SignerCap.PerType + 1, await copy.OfferAsync(RealScope.Scope, Revocations("root", SignerCap.PerType + 1)));
        Assert.Equal(0, copy.SignerCapRefusals);
    }

    // A high-S twin verifies too (verifiers accept both forms), so the storage key must not cover the signature value.
    [Fact]
    public async Task AHighSTwinOfAStoredRecord_AddsNoEntry()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var original = scope.Revocation("b", scope.IdentityOf("node-b"), "node-b");
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [original]));
        var count = copy.Records(RealScope.Scope).Count;

        var twin = original.Clone();
        twin.Signature.Value = ByteString.CopyFrom(HighS(original.Signature.Value.ToByteArray()));

        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [twin]));
        Assert.Equal(count, copy.Records(RealScope.Scope).Count);
        Assert.Contains(copy.Records(RealScope.Scope), r => r.Signature.Value == original.Signature.Value);
    }

    // r || (n - s) for a P-256 r || s.
    private static byte[] HighS(byte[] rs)
    {
        var n = System.Numerics.BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);
        var sValue = new System.Numerics.BigInteger(rs.AsSpan(32), isUnsigned: true, isBigEndian: true);
        var twin = (byte[])rs.Clone();
        (n - sValue).TryWriteBytes(twin.AsSpan(32), out _, isUnsigned: true, isBigEndian: true);
        return twin;
    }

    private static bool SignedBy(SignedRecord record, KeyId signer) =>
        KeyId.TryFromBytes(record.Signature.KeyId.Span, out var id) && id == signer;

    private List<SignedRecord> Revocations(string signer, int count) =>
        [.. Enumerable.Range(0, count).Select(i => scope.Revocation(signer, IdentityPrivateKey.Generate().PublicKey.KeyId, "node-x" + i))];
}
