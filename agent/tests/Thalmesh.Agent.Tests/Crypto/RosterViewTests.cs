using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// The key ids and scheduler claims in the roster view of local clients (contracts 2.5). Claims count as known only
/// after a whole roster came from a hub since the start.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterViewTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly FlakyBucket bucket = new();
    private readonly RosterCopy copy;
    private readonly IdentityRosters rosters;

    public RosterViewTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, clock.GetUtcNow().ToUnixTimeMilliseconds());
        copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket }, clock);
        rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
    }

    public void Dispose() => scope.Dispose();

    [Fact]
    public async Task EveryNode_HasTheKeyIdOfItsIdentityKey()
    {
        await SyncOf(new Hub(scope.Records)).RefreshAsync(CancellationToken.None);
        var view = View();
        Assert.Equal(["h1", "node-a", "node-b"], view.Nodes.Select(n => n.Node));
        Assert.All(view.Nodes, n => Assert.Equal(scope.IdentityOf(n.Node).ToBytes(), n.IdentityKeyId.ToByteArray()));
    }

    [Fact]
    public async Task AfterAFullFetch_TheClaimsAreListed()
    {
        SignedRecord[] claims = [scope.Claim("a", "node-a", "dispatcher", 3), scope.Claim("a", "node-b", "dispatcher", 2), scope.Claim("b", "node-b", "ci", 2)];
        await SyncOf(new Hub([.. scope.Records, .. claims])).RefreshAsync(CancellationToken.None);

        var view = View();
        Assert.True(view.ClaimsKnown);
        Assert.Equal(
            [
                new Proto.HostClaim { HostNode = "node-a", SchedulerRole = "dispatcher", Epoch = 3 },
                new Proto.HostClaim { HostNode = "node-b", Epoch = 2, Conflict = true },
            ],
            view.Claims);
    }

    [Fact]
    public async Task AfterAFullFetchWithoutClaims_TheyAreKnownAndEmpty()
    {
        await SyncOf(new Hub(scope.Records)).RefreshAsync(CancellationToken.None);
        Assert.True(View().ClaimsKnown);
        Assert.Empty(View().Claims);
    }

    [Fact]
    public async Task AStoredCopy_TheWatchAndAFetchThatFails_DoNotMakeClaimsKnown()
    {
        await copy.OfferAsync(RealScope.Scope, [.. scope.Records, scope.Claim("a", "node-b", "dispatcher", 1)]);
        rosters.ReloadAll();
        AssertUnknown();

        await SyncOf(new Hub([scope.Claim("a", "node-a", "dispatcher", 1)])).WatchAsync(CancellationToken.None);
        AssertUnknown();

        await Assert.ThrowsAsync<IOException>(() => SyncOf(new Hub(scope.Records, fail: true)).RefreshAsync(CancellationToken.None));
        AssertUnknown();
    }

    [Fact]
    public async Task WithoutAScopeRecord_ClaimsAreNotKnown()
    {
        await SyncOf(new Hub([])).RefreshAsync(CancellationToken.None);
        AssertUnknown();
    }

    [Fact]
    public async Task AnEmptyHub_DoesNotMakeAStoredCopysClaimsKnown()
    {
        await copy.OfferAsync(RealScope.Scope, [.. scope.Records, scope.Claim("a", "node-b", "dispatcher", 1)]);
        await SyncOf(new Hub([])).RefreshAsync(CancellationToken.None);
        AssertUnknown();
    }

    [Fact]
    public async Task AClaimThatCannotBeStored_MakesClaimsUnknownUntilAWholeFetchStoresIt()
    {
        SignedRecord[] before = [.. scope.Records, scope.Claim("a", "node-b", "dispatcher", 1)];
        var newer = scope.Claim("a", "node-b", "dispatcher", 2);
        await SyncOf(new Hub(before)).RefreshAsync(CancellationToken.None);
        Assert.True(View().ClaimsKnown);

        bucket.FailPuts = 1;
        await SyncOf(new Hub([.. before, newer])).RefreshAsync(CancellationToken.None);
        AssertUnknown();
        await SyncOf(new Hub([.. before, newer])).RefreshAsync(CancellationToken.None);
        Assert.Equal(2UL, Assert.Single(View().Claims).Epoch);

        bucket.FailPuts = 1;
        await SyncOf(new Hub([scope.Claim("a", "node-b", "dispatcher", 3)])).WatchAsync(CancellationToken.None);
        AssertUnknown();
    }

    [Fact]
    public async Task ASignerPastItsLimit_MakesClaimsUnknownUntilTheRootRevokesIt()
    {
        SignedRecord[] flood = [.. Enumerable.Range(0, SignerCap.PerType + 1).Select(i => scope.Revocation("b", IdentityPrivateKey.Generate().PublicKey.KeyId, "node-x" + i))];
        var hub = new Hub([.. scope.Records, .. flood]);
        await SyncOf(hub).RefreshAsync(CancellationToken.None);
        AssertUnknown();
        await SyncOf(hub).RefreshAsync(CancellationToken.None);
        AssertUnknown();

        await SyncOf(new Hub([scope.Revocation("root", scope.AdminB, string.Empty)])).WatchAsync(CancellationToken.None);
        await SyncOf(hub).RefreshAsync(CancellationToken.None);
        Assert.True(View().ClaimsKnown);
    }

    private void AssertUnknown()
    {
        Assert.False(View().ClaimsKnown);
        Assert.Empty(View().Claims);
    }

    private Proto.RosterView View() => LocalProto.ToProto(rosters.For(RealScope.Scope)!);

    private RosterSync SyncOf(Hub hub) => new(RealScope.Scope, hub, copy, rosters, new NoEvents());

    private sealed class Hub(IReadOnlyList<SignedRecord> records, bool fail = false) : IHubRoster
    {
        public async IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield return records;
            if (fail)
            {
                throw new IOException("the hub went away");
            }
        }

        public async IAsyncEnumerable<SignedRecord> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var record in records)
            {
                yield return record;
            }
        }

        public Task PutAsync(SignedRecord record, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class NoEvents : IRosterEvents
    {
        public Task SignOfLifeAsync(string scope, string node) => Task.CompletedTask;

        public Task RemovedAsync(string scope, string node) => Task.CompletedTask;

        public Task RevokedNowAsync(string scope, IReadOnlySet<string> nodes) => Task.CompletedTask;
    }
}
