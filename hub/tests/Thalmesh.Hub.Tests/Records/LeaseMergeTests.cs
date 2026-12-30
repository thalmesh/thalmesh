using Microsoft.Extensions.Time.Testing;
using NATS.Client.JetStream;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>What a hub keeps of a lease it reads from another hub, and how old a stored lease counts (contract 3.3).</summary>
public sealed class LeaseMergeTests
{
    private const string Role = "assistant";

    [Fact]
    public void EveryOrderOfArrivalEndsWithTheSameLease()
    {
        LeaseRecord L(string holder, ulong epoch, long renewed) => new() { HolderNode = holder, Epoch = epoch, RenewedAtUnixMs = renewed };
        LeaseRecord[] all = [L("node-b", 3, 90), L("node-a", 3, 10), L("node-a", 3, 20), L("node-a", 2, 99), L("node-c", 3, 95)];
        foreach (var order in Permutations(all))
        {
            Assert.Equal(all[2], order.Aggregate((kept, next) => LeaseOrder.Replaces(next, kept) ? next : kept));
        }

        Assert.All(all, l => Assert.False(LeaseOrder.Replaces(l, l)));
    }

    [Fact]
    public async Task AVoidLeaseGivesWayAndTheEpochBoundHoldsOnlyWhileALeaseIsAlive()
    {
        await using var f = await ApiFixture.StartAsync();
        var store = await StoreAsync(f, f.Clock);
        Assert.False(await MergeAsync(f, store, "hub", LoopbackScope.HubNode, 1)); // the hubs' own role is not copied
        Assert.False(await MergeAsync(f, store, Role, "node-n", LeaseStore.MaxFollow + 1)); // out of a hostile hub's reach
        Assert.False(await store.MergeAsync(f.Records.Scope, f.Records.Lease(Role, "node-n", 1, long.MaxValue), await f.Roster.StateAsync(), f.Verifier));
        Assert.True(await MergeAsync(f, store, Role, "node-n", LeaseStore.MaxCatchUp + 7)); // an empty store follows further than a put may go
        Assert.False(await MergeAsync(f, store, Role, "node-v", (2 * LeaseStore.MaxCatchUp) + 8));
        Assert.False(await MergeAsync(f, store, Role, "node-v", LeaseStore.MaxCatchUp + 6));
        Assert.False(await MergeAsync(f, store, Role, "node-v", LeaseStore.MaxCatchUp + 8, TimeSpan.FromMinutes(3))); // from the future

        var revoke = f.Records.Revocation("node-n", f.Scope.Mailboxes["node-n"], f.Scope.Keys["node-n"].Public);
        Assert.True((await f.Roster.PutAsync(revoke)).Item1.Ok);
        Assert.False(await MergeAsync(f, store, Role, "node-n", LeaseStore.MaxCatchUp + 9));
        Assert.True(await MergeAsync(f, store, Role, "node-v", 2)); // node-n's is void
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(await MergeAsync(f, store, Role, "node-v", LeaseStore.MaxCatchUp + 100)); // the stored one is over
    }

    // A hub that starts empty follows an old lease however far it is ahead. Then one such step per 10 minutes is all: a
    // hostile hub with a pile of old leases must not carry the epoch to its end.
    [Fact]
    public async Task OldLeasesAreFollowedButCannotCarryTheEpochFar()
    {
        await using var f = await ApiFixture.StartAsync();
        var store = await StoreAsync(f, f.Clock);
        var old = TimeSpan.FromMinutes(-13);
        Assert.True(await MergeAsync(f, store, Role, "node-n", 5000, old));
        Assert.False(await MergeAsync(f, store, Role, "node-n", 5001 + LeaseStore.MaxCatchUp, old));
        Assert.False(await MergeAsync(f, store, Role, "node-n", 5001 + LeaseStore.MaxCatchUp)); // nor one renewed now
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(await MergeAsync(f, store, Role, "node-n", 5001 + LeaseStore.MaxCatchUp, old));
    }

    // node-n and the hub were two hours ahead. node-n is gone, and its lease has the higher epoch.
    [Fact]
    public async Task ALeaseRenewedInTheFutureGivesWayTenMinutesAfterItWasStored()
    {
        await using var f = await ApiFixture.StartAsync();
        var state = await f.Roster.StateAsync();
        var ahead = new FakeTimeProvider(f.Clock.GetUtcNow().AddHours(2));
        var before = await StoreAsync(f, ahead);
        Assert.Null(await before.PutAsync(f.Records.Scope, Lease(f, ahead, Role, "node-n", 5), state, f.Verifier));
        var store = await StoreAsync(f, f.Clock);
        Assert.False(await MergeAsync(f, store, Role, "node-v", 1));
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(await MergeAsync(f, store, Role, "node-v", 1));
    }

    [Fact]
    public async Task APutWithARenewalTimeFarFromTheHubsClockIsRefusedWithTheReason()
    {
        await using var f = await ApiFixture.StartAsync();
        var store = await StoreAsync(f, f.Clock);
        var state = await f.Roster.StateAsync();
        foreach (var minutes in new[] { -12, -3, 3 })
        {
            var refusal = await store.PutAsync(f.Records.Scope, Lease(f, f.Clock, Role, "node-n", 1, TimeSpan.FromMinutes(minutes)), state, f.Verifier);
            Assert.Contains(minutes < 0 ? "behind this hub's clock" : "in the future", refusal ?? "stored", StringComparison.Ordinal);
        }

        Assert.Null(await store.PutAsync(f.Records.Scope, Lease(f, f.Clock, Role, "node-n", 1, TimeSpan.FromMinutes(-1)), state, f.Verifier));
    }

    // The hub's clock was two hours ahead when the lease was stored, and is right again now. Seen from the right clock
    // the lease was stored in two hours. The holder is gone.
    [Fact]
    public async Task ALeaseStoredByAClockThatWasAheadEndsTenMinutesAfterItIsSeen()
    {
        await using var f = await ApiFixture.StartAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddHours(-2)); // the store's time comes from nats-server: "now"
        var store = await StoreAsync(f, clock);
        var state = await f.Roster.StateAsync();
        Task<string?> Put(string node, ulong epoch) => store.PutAsync(f.Records.Scope, Lease(f, clock, Role, node, epoch), state, f.Verifier);
        Assert.Null(await Put("node-n", 1));
        Assert.Contains("held by node-n", await Put("node-v", 2), StringComparison.Ordinal);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(await Put("node-n", 1)); // a living holder keeps it
        Assert.NotNull(await Put("node-v", 2));
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.NotNull(await Put("node-v", 2));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await Put("node-v", 2));
    }

    private static IEnumerable<LeaseRecord[]> Permutations(LeaseRecord[] all) => all.Length < 2
        ? [all]
        : all.SelectMany((x, i) => Permutations([.. all[..i], .. all[(i + 1)..]]).Select(rest => (LeaseRecord[])[x, .. rest]));

    private static async Task<LeaseStore> StoreAsync(ApiFixture f, TimeProvider clock) =>
        new(await new NatsKVContext(new NatsJSContext(f.Scope.State)).CreateStoreAsync("LEASE_TEST"), clock);

    private static SignedRecord Lease(ApiFixture f, TimeProvider clock, string role, string holder, ulong epoch, TimeSpan offset = default) =>
        f.Records.Lease(role, holder, epoch, (clock.GetUtcNow() + offset).ToUnixTimeMilliseconds());

    private static async Task<bool> MergeAsync(ApiFixture f, LeaseStore store, string role, string holder, ulong epoch, TimeSpan offset = default) =>
        await store.MergeAsync(f.Records.Scope, Lease(f, f.Clock, role, holder, epoch, offset), await f.Roster.StateAsync(), f.Verifier);
}
