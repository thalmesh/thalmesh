using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Messaging.V1;
using static Thalmesh.Hub.Tests.Records.RosterCopierTests;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The roster copy's review cases: when this hub counts as caught up, error answers, cursors, recreated buckets,
/// remembered refusals, limits, and records a peer must not get in.
/// </summary>
public sealed class RosterCopierReviewTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Mb1 = "zan6augvpjvs42mxeb4c";

    [Fact]
    public async Task APeerIsCaughtUpWithOnlyAfterAFullReadSinceItWasLastUnreachable()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_CAUGHT");
        await using var peers = new FakePeers();
        var records = new List<SignedRecord> { t.ScopeRecord("hub-self"), t.AdminRecord(), t.NodeRecord("node-a", Mb1, Nk1) };
        peers.Silences("hub-b"); // the holder does not answer in round 0
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.False(copier.CaughtUpWith(["hub-b"]));

        peers.Serves("hub-b", records); // it answers now
        Assert.False(copier.CaughtUpWith(["hub-b"])); // not before a full read
        await copier.RefreshAsync();
        Assert.True(copier.CaughtUpWith(["hub-b"]));

        peers.Answers("hub-b", _ => [0xff, 0x01]); // a partial read after a complete one
        await copier.RefreshAsync();
        Assert.False(copier.CaughtUpWith(["hub-b"]));
        peers.Silences("hub-b");
        await copier.RefreshAsync();
        Assert.False(copier.CaughtUpWith(["hub-b"]));
    }

    [Fact]
    public async Task AnEmptyAnswerFromTheStartIsNotAnEmptyRoster()
    {
        await using var f = await ApiFixture.StartAsync();
        var (_, store) = await FreshStoreAsync(f, "COPY_EMPTY");
        await using var peers = new FakePeers();
        peers.Answers("hub-b", _ => []);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.False(copier.CaughtUpWith(["hub-b"]));
        Assert.Equal(1, copier.Counters.Garbage);
    }

    [Fact]
    public async Task AFailedRosterGetGetsNoAnswerInsteadOfAnEmptyOne()
    {
        await using var f = await ApiFixture.StartAsync();
        await Assert.ThrowsAnyAsync<NatsException>(async () => await f.App.RequestAsync<byte[], byte[]>(
            HubApi.RosterGet(LoopbackScope.Scope), [0xff, 0xff, 0xff], replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(1) }));
    }

    [Fact]
    public async Task ACutRefreshResumesWhereItStoppedAndTheTenMinuteLimitHolds()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_SLOW");
        var scope = t.ScopeRecord("hub-self");
        await using var peers = new FakePeers();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        peers.Answers("hub-slow", after =>
        {
            clock.Advance(TimeSpan.FromMinutes(1)); // each chunk takes a minute
            return new RosterChunk { Revision = after + 1, More = true, Records = { scope } }.ToByteArray();
        });
        var copier = Copier(f, peers, store, clock);
        await copier.RefreshAsync();
        Assert.Equal((1, 10), (copier.Counters.Cut, (int)copier.Counters.Chunks));
        var before = peers.Asked.Count;
        await copier.RefreshAsync();
        Assert.Equal(10UL, peers.Asked[before].After); // goes on from revision 10, not from the start
    }

    [Fact]
    public async Task ARecreatedPeerBucketIsReadAgainFromTheStartInTheSameRefresh()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_RECREATED");
        await using var peers = new FakePeers();
        var entries = new List<(string Key, ulong Revision, SignedRecord Record)>
        {
            ("scope.1", 1, t.ScopeRecord("hub-self")),
            ("admin.x", 2, t.AdminRecord()),
            ("node.node-a", 3, t.NodeRecord("node-a", Mb1, Nk1)),
            ("filler.4", 4, t.ScopeRecord("hub-self")),
            ("filler.5", 5, t.ScopeRecord("hub-self")),
        };
        peers.ServesEntries("hub-b", () => entries);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.NotNull((await store.StateAsync()).ValidNode("node-a"));

        // The peer's bucket is recreated: two records, revisions 1 and 2 (below the cursor 5); one is a revocation.
        entries = [("admin.x", 1, t.AdminRecord()), ("revoked.a", 2, t.Revocation("node-a", Mb1, Nk1))];
        await copier.RefreshAsync();
        Assert.Null((await store.StateAsync()).ValidNode("node-a"));
        Assert.True(copier.CaughtUpWith(["hub-b"]));
    }

    [Fact]
    public async Task ARefusedRecordIsRememberedUntilTheKnownSignersChange()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_REFUSED");
        await using var peers = new FakePeers();
        var orphan = t.NodeRecordBy(t.Admin2, "node-a", DeviceKind.Node, Mb1, Nk1, 1); // its admin is not known here
        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord(), orphan]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync(); // round 0 (full)
        var before = peers.Asked.Count;
        await copier.RefreshAsync(); // the refusal does not force a full re-read
        Assert.NotEqual(0UL, peers.Asked[before].After);
        Assert.Null((await store.StateAsync()).ValidNode("node-a"));

        Assert.Equal(PutOutcome.Stored, (await store.PutAsync(t.AdminRecord(admin: t.Admin2))).Outcome); // signers change
        before = peers.Asked.Count;
        await copier.RefreshAsync();
        Assert.Equal(0UL, peers.Asked[before].After); // offered again from the start
        Assert.NotNull((await store.StateAsync()).ValidNode("node-a"));
    }

    [Fact]
    public async Task APeerCannotBringInAForgedRecordOrAnOlderEpoch()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_FORGED");
        foreach (var r in new[] { t.ScopeRecord("hub-self"), t.AdminRecord(), t.NodeRecord("node-a", Mb1, Nk1), t.EpochRecord("node-a", "node-a", 9) })
        {
            await store.PutAsync(r);
        }

        await using var peers = new FakePeers();
        var forger = new TestSigner();
        var forged = forger.Sign(RecordType.Admin, AdminRecord.Parser.ParseFrom(t.AdminRecord(admin: forger).Record)); // not root-signed
        var wrongSigner = t.Identities["node-a"].Sign(RecordType.Node, NodeRecord.Parser.ParseFrom(t.NodeRecord("node-x", "u7rosnvdbooylckkh5sf", Nk1).Record));
        peers.Serves("hub-b", [forged, wrongSigner, t.EpochRecord("node-a", "node-a", 5)]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        var s = await store.StateAsync();
        Assert.Null(s.ValidAdmin(forger.KeyIdHex));
        Assert.Null(s.ValidNode("node-x"));
        Assert.Equal(9, s.CurrentEpoch("node-a")!.CreatedAtUnixMs);
        Assert.Equal(0, copier.Counters.Stored);
    }

    [Fact]
    public async Task ARevokedPeerIsNoLongerATarget()
    {
        await using var f = await ApiFixture.StartAsync(secondHub: true);
        var s = f.Scope;
        var snapshot = s.Roster with
        {
            Hubs = [LoopbackScope.HubNode, "hub-w"],
            Nodes = s.Roster.Nodes.Select(n => n.Id == "hub-w" ? n with { AppUrls = ["wss://127.0.0.1:1"] } : n).ToList(),
        };
        await using var links = new PeerLinks(LoopbackScope.HubNode, s.Service, () => snapshot, NatsAuthOpts.Default, (_, _, _, _) => false);
        Assert.Contains(links.Targets(), t => t.Hub == "hub-w");
        snapshot = snapshot with { Nodes = snapshot.Nodes.Where(n => n.Id != "hub-w").ToList() }; // revoked: no longer a valid node
        Assert.DoesNotContain(links.Targets(), t => t.Hub == "hub-w");
    }
}
