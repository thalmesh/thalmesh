using System.Diagnostics;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;
using Xunit.Abstractions;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// The roster copy's cached evaluated state and its write failures (contracts 3.3): an offer costs little at a
/// thousand records with a root revocation stored, a failed put is retried by the next offer and gives back its
/// signer-cap place, an old-scheme entry is removed only once its record is held under its own key, and an epoch
/// record over 1 KiB is refused.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterCacheTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope = new(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, 1_800_000_000_000);

    public void Dispose() => scope.Dispose();

    [Fact]
    public async Task OneOffer_AtAThousandRecordsWithARootRevocation_CostsWellUnder10Ms()
    {
        var copy = NewCopy(new MemoryKvBucket("ROSTER"));
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-b"), "node-b")]);
        var claims = Enumerable.Range(0, 1020).Select(i => scope.ClaimFor("n-" + i, MailboxId.New())).ToList();
        foreach (var chunk in claims.Take(1000).Chunk(256))
        {
            await copy.OfferAsync(RealScope.Scope, chunk);
        }

        var costs = new List<double>();
        foreach (var claim in claims.Skip(1000))
        {
            var watch = Stopwatch.StartNew();
            Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [claim]));
            costs.Add(watch.Elapsed.TotalMilliseconds);
        }

        var median = costs.Order().ElementAt(costs.Count / 2);
        output.WriteLine($"median offer {median:F2} ms at {copy.Records(RealScope.Scope).Count} records");
        Assert.True(median < 10, "median offer " + median + " ms");
    }

    [Fact]
    public async Task AFailedPut_IsRetriedByTheNextOffer_AndGivesBackItsCapPlace()
    {
        var bucket = new FlakyBucket();
        var copy = NewCopy(bucket);
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var revocation = scope.Revocation("b", scope.IdentityOf("node-b"), "node-b");

        bucket.FailPuts = 1;
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [revocation]));
        Assert.Equal(1, copy.WriteFailures);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [revocation]));
        Assert.Contains(copy.Records(RealScope.Scope), r => r.Key() == revocation.Key());
    }

    [Fact]
    public void ACapPlace_GivenBack_CanBeTakenAgain()
    {
        var cap = new SignerCap(scope.Root, []);
        var records = Enumerable.Range(0, SignerCap.PerType).Select(i => scope.Revocation("b", Thalmesh.Identity.Keys.IdentityPrivateKey.Generate().PublicKey.KeyId, "x" + i)).ToList();
        Assert.All(records, r => Assert.True(cap.TryTake(r)));
        var one = scope.Revocation("b", scope.IdentityOf("node-a"), "node-a");
        Assert.False(cap.TryTake(one));

        cap.Release(records[0]);

        Assert.True(cap.TryTake(one));
    }

    [Fact]
    public async Task AnOldSchemeEntry_StaysWhenItsRecordCouldNotBeWrittenUnderItsOwnKey()
    {
        var bucket = new FlakyBucket();
        var seed = NewCopy(bucket);
        await seed.OfferAsync(RealScope.Scope, scope.Records);
        var revocation = scope.Revocation("a", scope.IdentityOf("node-b"), "node-b");
        await bucket.PutAsync("revoked.old-scheme", revocation.ToByteArray());

        bucket.FailPuts = 1;
        await NewCopy(bucket).LoadAsync();
        Assert.NotNull(await bucket.GetAsync("revoked.old-scheme"));

        var copy = NewCopy(bucket);
        await copy.LoadAsync();
        Assert.Null(await bucket.GetAsync("revoked.old-scheme"));
        Assert.NotNull(await bucket.GetAsync(revocation.Key()));
    }

    [Fact]
    public async Task AnEpochRecordOver1KiB_IsRefused()
    {
        var copy = NewCopy(new MemoryKvBucket("ROSTER"));
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var big = RosterRecords.Sign(scope.IdentityKey("node-b"), RecordType.EpochKey, new EpochKeyRecord
        {
            Scope = RealScope.Scope,
            NodeId = "node-b",
            EpochKeyId = ByteString.CopyFrom(new byte[16]),
            PublicKey = ByteString.CopyFrom(new byte[RecordCheck.MaxSmallBytes]),
            CreatedAtUnixMs = now,
        });

        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [big]));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.NewEpochRecord("node-b", now)]));
    }

    private RosterCopy NewCopy(IKvBucket bucket) =>
        new(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket }, clock);
}
