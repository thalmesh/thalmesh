using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// The cached state of the roster copy (contracts 3.3) agrees with a copy built fresh from the same records: every
/// record that can change whether a root revocation counts re-checks it, the signer-cap place of a failed put comes
/// back, and the state is rebuilt after a prune.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterCacheTriggerTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope = new(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, 1_800_000_000_000);

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public void Dispose() => scope.Dispose();

    // V4 reads the NodeRecords of every admin whose root-signed record is well formed. Admin b's first record is not (a
    // malformed nats_user, A2), so its NodeRecord for node-d is stored but does not stand against a root revocation
    // naming another node; the root's corrected record for b makes it stand, and the revocation stops counting.
    [Fact]
    public async Task AnAdminRecord_ReChecksRootRevocations()
    {
        var copy = NewCopy();
        await copy.OfferAsync(RealScope.Scope, [.. scope.Records.Where(r => !IsAdminB(r)), scope.AdminReissue("b", "not-an-nkey", 5_000)]);
        var claim = NodeRecord.Parser.ParseFrom(scope.ClaimWithKey("node-d", MailboxId.New(), Now - 1000, out var identity).Record);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [RosterRecords.Sign(scope.AdminBKey, RecordType.Node, claim)]));
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", identity.PublicKey.KeyId, "node-c")]);
        Assert.Contains(identity.PublicKey.KeyId, RootRevoked(copy));
        var epoch = EpochRotation.Record(identity, RealScope.Scope, "node-d", EpochKeyPair.Generate(Now));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [epoch]));

        await copy.OfferAsync(RealScope.Scope, [scope.AdminReissue("b", Thalmesh.Agent.Tests.Node.TestNodeSettings.NewUser().Public, 6_000)]);

        var fresh = NewCopy();
        await fresh.OfferAsync(RealScope.Scope, copy.Records(RealScope.Scope));
        Assert.Empty(RootRevoked(fresh));
        Assert.Equal(RootRevoked(fresh), RootRevoked(copy));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [epoch]));
        Assert.Equal(Fresh(copy), Keys(copy));
    }

    // A root revocation of a key no NodeRecord carries counts; once a NodeRecord for another node carries that key,
    // V4 refuses it, and the key may sign again.
    [Fact]
    public async Task ANodeRecordCarryingATargetedKey_ReChecksRootRevocations()
    {
        var copy = NewCopy();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var claim = scope.ClaimWithKey("node-d", MailboxId.New(), Now - 1000, out var identity);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", identity.PublicKey.KeyId, "node-c")]);

        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [claim]));

        var epoch = EpochRotation.Record(identity, RealScope.Scope, "node-d", EpochKeyPair.Generate(Now));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [epoch]));
        Assert.Equal(Fresh(copy), Keys(copy));
    }

    [Fact]
    public async Task AFailedPutAtTheCap_GivesItsPlaceBack()
    {
        var bucket = new FlakyBucket();
        var copy = NewCopy(bucket);
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var held = copy.Records(RealScope.Scope).Count(r => r.Type == RecordType.Revocation);
        await copy.OfferAsync(RealScope.Scope, Revocations(SignerCap.PerType - 1 - held));

        bucket.FailPuts = 1;
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, Revocations(1)));

        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, Revocations(1)));
        Assert.Equal(0, copy.SignerCapRefusals);
    }

    [Fact]
    public async Task APrune_RebuildsTheState()
    {
        var copy = NewCopy();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var epochs = Enumerable.Range(1, RosterRecordKey.EpochsKept).Select(i => scope.NewEpochRecord("node-b", Now - (i * 1000))).ToList();

        await copy.OfferAsync(RealScope.Scope, epochs);

        Assert.Equal(RosterRecordKey.EpochsKept, copy.Records(RealScope.Scope).Count(r => r.Type == RecordType.EpochKey && EpochKeyRecord.Parser.ParseFrom(r.Record).NodeId == "node-b"));
        Assert.False(copy.CachedState(RealScope.Scope)!.Crowded);
    }

    // A NodeRecord whose key_id field (not its identity key) is the target: V4 reads the field, so it alone must
    // trigger the re-check.
    [Fact]
    public async Task ANodeRecordWhoseKeyIdFieldIsATarget_ReChecksRootRevocations()
    {
        var copy = NewCopy();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var target = IdentityPrivateKey.Generate().PublicKey.KeyId;
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", target, "node-c")]);
        Assert.Contains(target, copy.CachedState(RealScope.Scope)!.Named.RootRevoked);

        var claim = NodeRecord.Parser.ParseFrom(scope.ClaimWithKey("node-d", MailboxId.New(), Now - 1000, out _).Record);
        claim.KeyId = Google.Protobuf.ByteString.CopyFrom(target.Span);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [RosterRecords.Sign(scope.AdminBKey, RecordType.Node, claim)]));

        var fresh = NewCopy();
        await fresh.OfferAsync(RealScope.Scope, copy.Records(RealScope.Scope));
        Assert.DoesNotContain(target, fresh.CachedState(RealScope.Scope)!.Named.RootRevoked);
        Assert.Equal(fresh.CachedState(RealScope.Scope)!.Named.RootRevoked.Order(), copy.CachedState(RealScope.Scope)!.Named.RootRevoked.Order());
    }

    [Fact]
    public async Task AFailedPurge_IsTriedAgainByTheNextOffer()
    {
        var bucket = new FlakyBucket();
        var copy = NewCopy(bucket);
        await copy.OfferAsync(RealScope.Scope, scope.Records);

        bucket.FailPurges = 1;
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-b"), "node-b")]);
        Assert.Equal(1, EpochsOf(copy, "node-b"));

        await copy.OfferAsync(RealScope.Scope, [scope.ClaimFor("node-x", MailboxId.New())]);
        Assert.Equal(0, EpochsOf(copy, "node-b"));
    }

    // Cancelled after a root revocation was stored and before the pass settled: the next offer settles first, so a
    // record from the revoked key is refused rather than checked against the stale state.
    [Fact]
    public async Task AnOfferCancelledBeforeItSettled_IsSettledByTheNext()
    {
        var bucket = new FlakyBucket();
        var copy = NewCopy(bucket);
        await copy.OfferAsync(RealScope.Scope, scope.Records);

        bucket.CancelAtPut = 2;
        await Assert.ThrowsAsync<OperationCanceledException>(() => copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-b"), "node-b"), scope.ClaimFor("node-x", MailboxId.New())]));

        var epoch = scope.NewEpochRecord("node-b", Now);
        await copy.OfferAsync(RealScope.Scope, [epoch]);
        Assert.DoesNotContain(epoch.Key(), bucket.Puts);
    }

    [Fact]
    public async Task ACancelledPutAtTheCap_GivesItsPlaceBack()
    {
        var bucket = new FlakyBucket();
        var copy = NewCopy(bucket);
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var held = copy.Records(RealScope.Scope).Count(r => r.Type == RecordType.Revocation);
        await copy.OfferAsync(RealScope.Scope, Revocations(SignerCap.PerType - 1 - held));

        bucket.CancelAtPut = 1;
        await Assert.ThrowsAsync<OperationCanceledException>(() => copy.OfferAsync(RealScope.Scope, Revocations(1)));

        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, Revocations(1)));
    }

    private bool IsAdminB(SignedRecord record) =>
        record.Type == RecordType.Admin && AdminRecord.Parser.ParseFrom(record.Record).KeyId.Span.SequenceEqual(scope.AdminB.Span);

    private static HashSet<KeyId> RootRevoked(RosterCopy copy) => copy.CachedState(RealScope.Scope)!.Named.RootRevoked;

    private static int EpochsOf(RosterCopy copy, string node) =>
        copy.Records(RealScope.Scope).Count(r => r.Type == RecordType.EpochKey && EpochKeyRecord.Parser.ParseFrom(r.Record).NodeId == node);

    private List<SignedRecord> Revocations(int count) =>
        [.. Enumerable.Range(0, count).Select(i => scope.Revocation("b", IdentityPrivateKey.Generate().PublicKey.KeyId, "node-x" + i))];

    // The keys a copy built fresh from copy's records keeps after offering them all.
    private List<string> Fresh(RosterCopy copy)
    {
        var fresh = NewCopy();
        fresh.OfferAsync(RealScope.Scope, copy.Records(RealScope.Scope)).GetAwaiter().GetResult();
        return Keys(fresh);
    }

    private static List<string> Keys(RosterCopy copy) => [.. copy.Records(RealScope.Scope).Select(r => r.Key()).Order(StringComparer.Ordinal)];

    private RosterCopy NewCopy(IKvBucket? bucket = null) =>
        new(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket ?? new MemoryKvBucket("ROSTER") }, clock);
}
