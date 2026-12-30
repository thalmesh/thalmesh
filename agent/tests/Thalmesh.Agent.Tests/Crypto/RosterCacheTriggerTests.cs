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
/// The cached state of the roster copy (contracts 3.3) agrees with a copy built fresh from the same records: a
/// stored root revocation counts from then on, the signer-cap place of a failed put comes
/// back, and the state is rebuilt after a prune.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterCacheTriggerTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope = new(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, 1_800_000_000_000);

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public void Dispose() => scope.Dispose();

    // Only the root's revocations decide which keys are root-revoked, so the cached set agrees with a fresh one after a
    // NodeRecord of the key and a new AdminRecord of that record's signer.
    [Fact]
    public async Task ARootRevocation_IsReadFromTheRootsRevocationsAlone()
    {
        var copy = NewCopy();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var claim = scope.ClaimWithKey("node-d", MailboxId.New(), Now - 1000, out var identity);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", identity.PublicKey.KeyId, "node-c")]);
        Assert.Contains(identity.PublicKey.KeyId, RootRevoked(copy));

        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [claim]));
        await copy.OfferAsync(RealScope.Scope, [scope.AdminReissue("a", Thalmesh.Agent.Tests.Node.TestNodeSettings.NewUser().Public, 6_000)]);

        var epoch = EpochRotation.Record(identity, RealScope.Scope, "node-d", EpochKeyPair.Generate(Now));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [epoch]));
        Assert.Contains(identity.PublicKey.KeyId, RootRevoked(copy));
        Assert.Equal(Fresh(copy), Keys(copy));
    }

    // Stored but malformed (V4): it revokes nothing, in the copy as in evaluation.
    [Fact]
    public async Task ARootRevocationWithAMalformedMailbox_RevokesNothing()
    {
        var copy = NewCopy();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var revocation = RevocationRecord.Parser.ParseFrom(scope.Revocation("root", scope.IdentityOf("node-b"), "node-b").Record);
        revocation.Mailbox = "Not-A-Mailbox";
        await copy.OfferAsync(RealScope.Scope, [RosterRecords.Sign(scope.RootKey, RecordType.Revocation, revocation)]);

        Assert.Empty(RootRevoked(copy));
        Assert.Equal(1, EpochsOf(copy, "node-b"));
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
