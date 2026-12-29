using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>The security re-review's probes of the roster copy (contracts 3.3), kept as regression tests.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class ProbeRosterTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;

    public ProbeRosterTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, Now);
    }

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public void Dispose() => scope.Dispose();

    private IdentityPrivateKey IdentityKey(string node) => scope.IdentityKey(node);

    private (RosterCopy Copy, IdentityRosters Rosters, MemoryKvBucket Bucket) Fresh()
    {
        var bucket = new MemoryKvBucket("ROSTER");
        var copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket }, clock);
        return (copy, new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock), bucket);
    }

    // Probe 1: anyone who can publish on roster.watch (any scope user, no key) can append unknown fields to the
    // SignedRecord envelope of a legit record; each variant hashes differently and is stored as a new entry.
    [Fact]
    public async Task Probe1_UnknownEnvelopeFields_DoNotGrowTheCopy()
    {
        var (copy, _, _) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var before = copy.Records(RealScope.Scope).Count;
        var legit = scope.Records[0].ToByteArray();
        var stored = 0;
        for (var i = 1; i <= 100; i++)
        {
            var bytes = legit.Concat(new byte[] { 0xF8, 0x07, (byte)i }).ToArray(); // field 127, varint i
            var variant = SignedRecord.Parser.ParseFrom(bytes);
            stored += await copy.OfferAsync(RealScope.Scope, [variant]);
        }

        Assert.True(stored == 0, "stored=" + stored + " before=" + before + " after=" + copy.Records(RealScope.Scope).Count);
    }

    // Probe 2: node-a's identity key signs 8 EpochKeyRecords for node-b with a far-future created_at. They pass
    // RecordCheck (signer known), PruneEpochs groups them under node-b and ranks them at the cap, so node-b's real
    // epoch record is purged. The loader then rejects the forged ones (E1/E3): node-b has no epoch key.
    [Fact]
    public async Task Probe2_AnotherNodesKey_CannotEvictANodesEpochKey()
    {
        var (copy, rosters, _) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        rosters.Reload(RealScope.Scope);
        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetCurrentEpochKey("node-b", out _));

        var attacker = IdentityKey("node-a");
        var forged = Enumerable.Range(0, 8)
            .Select(i => EpochRotation.Record(attacker, RealScope.Scope, "node-b", EpochKeyPair.Generate(long.MaxValue / 4 + i)))
            .ToList();
        var stored = await copy.OfferAsync(RealScope.Scope, forged);
        rosters.Reload(RealScope.Scope);

        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetCurrentEpochKey("node-b", out _), "stored forged=" + stored);
    }

    // Probe 3: a revoked node's key still makes the copy store records (revocations of arbitrary key ids).
    [Fact]
    public async Task Probe3_ARevokedNodesKey_CannotGrowTheCopy()
    {
        var (copy, _, _) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-a"), "node-a")]);
        var attacker = IdentityKey("node-a");
        var stored = 0;
        for (var i = 0; i < 100; i++)
        {
            var junk = RosterRecords.Sign(attacker, RecordType.Revocation, new RevocationRecord { Scope = RealScope.Scope, KeyId = ByteString.CopyFrom(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), NodeId = "x" });
            stored += await copy.OfferAsync(RealScope.Scope, [junk]);
        }

        Assert.Equal(0, stored);
    }

    // Probe 4: the node's own epoch record dated in the future (clock skew) is rejected by the loader (E3) but
    // ranks at the cap in pruning, ahead of every valid record.
    [Fact]
    public async Task Probe4_FutureEpochRecordsRankAboveValidOnes()
    {
        var (copy, rosters, _) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var own = IdentityKey("node-b");
        await copy.OfferAsync(RealScope.Scope, Enumerable.Range(0, 8).Select(i => EpochRotation.Record(own, RealScope.Scope, "node-b", EpochKeyPair.Generate(Now + 86_400_000 + i))).ToList());
        clock.Advance(TimeSpan.FromHours(1));
        await copy.OfferAsync(RealScope.Scope, [scope.NewEpochRecord("node-b", Now)]);
        rosters.Reload(RealScope.Scope);

        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetCurrentEpochKey("node-b", out _));
    }
}
