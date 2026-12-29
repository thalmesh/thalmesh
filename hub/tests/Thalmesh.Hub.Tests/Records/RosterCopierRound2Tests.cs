using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using NATS.Client.JetStream;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Service;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Messaging.V1;
using static Thalmesh.Hub.Tests.Records.RosterCopierTests;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The roster copy's second review round: the lease loop's caught-up gate with a real decider, a forged twin from one
/// peer next to the genuine record from another, failed writes, and what counts as a change of the known signers.
/// </summary>
public sealed class RosterCopierRound2Tests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Mb1 = "zan6augvpjvs42mxeb4c";
    private static readonly string[] Order = ["hub-self", "hub-b"];

    [Fact]
    public async Task ADeadHolderIsTakenOverOnceItsLeaseIsStale()
    {
        await using var f = await ApiFixture.StartAsync();
        var (_, store) = await FreshStoreAsync(f, "GATE_DEAD");
        await using var peers = new FakePeers();
        peers.Silences("hub-b");
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        var gate = PeerWiring.CaughtUpGate(copier);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var decider = new HubLeaseDecider("hub-self", clock, TimeSpan.FromMinutes(10));
        var snap = new PeerLeaseSnapshot([new LeaseView("hub-b", 5, 1)], new HashSet<string> { "hub-self" });
        // Its own lease path not yet proven, this hub waits for the dead holder's lease to go stale, then takes it.
        Assert.Equal(LeaseAction.StandBy, decider.Decide(snap.Views, Order, snap.Reachable, gate(snap), failBackReady: false).Action);
        clock.Advance(TimeSpan.FromMinutes(11));
        var d = decider.Decide(snap.Views, Order, snap.Reachable, gate(snap), failBackReady: false);
        Assert.Equal((LeaseAction.TakeOver, 6UL, false), (d.Action, d.Epoch, d.FailBack));
    }

    [Fact]
    public async Task ARevokedHolderIsTakenOverAtOnce()
    {
        await using var f = await ApiFixture.StartAsync();
        var (_, store) = await FreshStoreAsync(f, "GATE_REVOKED");
        await using var peers = new FakePeers(); // the revoked holder is no target at all
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        var gate = PeerWiring.CaughtUpGate(copier);
        var decider = new HubLeaseDecider("hub-self", new FakeTimeProvider(DateTimeOffset.UtcNow), TimeSpan.FromMinutes(10));
        var snap = new PeerLeaseSnapshot([new LeaseView("hub-b", 5, 1, HolderValid: false)], new HashSet<string> { "hub-self" });
        var d = decider.Decide(snap.Views, Order, snap.Reachable, gate(snap), failBackReady: true);
        Assert.Equal((LeaseAction.TakeOver, 6UL), (d.Action, d.Epoch));
    }

    [Fact]
    public async Task AHolderThatAnswersAgainIsNotTakenBackBeforeItsRosterIsCopied()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "GATE_BACK");
        await using var peers = new FakePeers();
        peers.Silences("hub-b");
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        var gate = PeerWiring.CaughtUpGate(copier);
        var decider = new HubLeaseDecider("hub-self", new FakeTimeProvider(DateTimeOffset.UtcNow), TimeSpan.FromMinutes(10));
        var snap = new PeerLeaseSnapshot([new LeaseView("hub-b", 5, 1)], new HashSet<string> { "hub-self", "hub-b" }); // it answers lease.get
        Assert.Equal(LeaseAction.StandBy, decider.Decide(snap.Views, Order, snap.Reachable, gate(snap), failBackReady: true).Action);

        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord()]);
        await copier.RefreshAsync();
        var d = decider.Decide(snap.Views, Order, snap.Reachable, gate(snap), failBackReady: true);
        Assert.Equal((LeaseAction.TakeOver, true), (d.Action, d.FailBack));
    }

    [Fact]
    public async Task AForgedTwinFromOnePeerDoesNotHideTheGenuineRecordFromAnother()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_TWIN");
        await using var peers = new FakePeers();
        var genuine = t.NodeRecord("node-a", Mb1, Nk1);
        var twin = genuine.Clone();
        var sig = twin.Signature.Value.ToByteArray();
        sig[^1] ^= 1;
        twin.Signature = new Signature(twin.Signature) { Value = ByteString.CopyFrom(sig) };
        peers.Serves("hub-x", [t.ScopeRecord("hub-self"), t.AdminRecord(), twin]); // read first, every round
        peers.Serves("hub-y", [t.ScopeRecord("hub-self"), t.AdminRecord(), genuine]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.NotNull((await store.StateAsync()).ValidNode("node-a"));
        Assert.True(copier.CaughtUpWith(["hub-x", "hub-y"]));
    }

    [Fact]
    public async Task FailedWritesAreNotCaughtUpAndTheRevocationsAreReadOnceMore()
    {
        await using var f = await ApiFixture.StartAsync();
        var t = new TestRoster(LoopbackScope.Scope);
        var records = new[] { t.ScopeRecord("hub-self"), t.AdminRecord(), t.NodeRecord("node-a", Mb1, Nk1), t.Revocation("node-a", Mb1, Nk1) };
        var limit = records[2].CalculateSize() - 1; // the node record is the largest: only its write fails
        Assert.True(records.Where((_, i) => i != 2).All(r => r.CalculateSize() <= limit));
        var kv = new NatsKVContext(new NatsJSContext(f.Scope.State));
        var store = new RosterStore(await kv.CreateStoreAsync(new NatsKVConfig("COPY_FAILS") { MaxValueSize = limit }), t.Verifier());
        await using var peers = new FakePeers { ChunkSize = 8 };
        peers.Serves("hub-b", records);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.True(copier.Counters.Failed > 0, copier.Counters.ToString());
        Assert.False(copier.CaughtUpWith(["hub-b"]));
        Assert.Equal(2, peers.Asked.Count(a => a.Hub == "hub-b" && a.After == 0)); // the revocation-only pass
        var before = peers.Asked.Count;
        await copier.RefreshAsync();
        Assert.Equal(0UL, peers.Asked[before].After); // the cursor did not move past the failed record
    }

    [Fact]
    public async Task AStoreThatDoesNotChangeTheSignersDoesNotReopenRefusedRecords()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_SAMESIGNERS");
        await using var peers = new FakePeers();
        var orphan = t.NodeRecordBy(t.Admin2, "node-a", DeviceKind.Node, Mb1, Nk1, 1); // its admin is not known here
        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord(), orphan]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        await store.PutAsync(t.Revocation("node-a", Mb1, Nk1)); // a store that names no new signer
        var before = peers.Asked.Count;
        await copier.RefreshAsync();
        Assert.NotEqual(0UL, peers.Asked[before].After);
    }
}
