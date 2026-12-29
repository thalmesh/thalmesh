using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using NATS.Client.JetStream;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The hub-to-hub roster copy into a fresh ROSTER bucket on a real nats-server: from stand-in peers (union, garbage, a
/// full bucket, signer order, the chunk limit) and from a real hub over wss with a peer user.
/// </summary>
public sealed class RosterCopierTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Nk2 = "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ";
    private const string Mb1 = "zan6augvpjvs42mxeb4c";
    private const string Mb2 = "n6sia6tfe732nvp7jrq5";

    [Fact]
    public async Task TheStoreEndsWithTheUnionOfEveryPeerAndIsCaughtUp()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_UNION");
        await using var peers = new FakePeers();
        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord(), t.NodeRecord("node-a", Mb1, Nk1)]);
        peers.Serves("hub-c", [t.ScopeRecord("hub-self"), t.AdminRecord(), t.NodeRecord("node-b", Mb2, Nk2), t.Revocation("node-a", Mb1, Nk1)]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        var s = await store.StateAsync();
        Assert.Null(s.ValidNode("node-a")); // hub-c's revocation applies to hub-b's node
        Assert.NotNull(s.ValidNode("node-b"));
        Assert.True(copier.CaughtUpWith(["hub-b", "hub-c"]));
        Assert.Equal(5, copier.Counters.Stored); // the scope and admin records twice, stored once
        await copier.RefreshAsync();
        Assert.Equal(5, copier.Counters.Stored);
    }

    [Fact]
    public async Task APeerServingGarbageIsCountedAndTheOthersAreStillCopied()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_GARBAGE");
        await using var peers = new FakePeers();
        peers.Answers("hub-bad", _ => [0xff, 0x00, 0x13, 0x37]);
        peers.Answers("hub-stuck", after => new RosterChunk { Revision = after, More = true, Records = { t.AdminRecord() } }.ToByteArray());
        peers.Serves("hub-good", [t.ScopeRecord("hub-self"), t.AdminRecord(), t.NodeRecord("node-a", Mb1, Nk1)]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.NotNull((await store.StateAsync()).ValidNode("node-a"));
        Assert.Equal(2, copier.Counters.Garbage);
        Assert.True(copier.CaughtUpWith(["hub-good"]));
        Assert.False(copier.CaughtUpWith(["hub-good", "hub-bad"])); // read only in part
        Assert.False(copier.CaughtUpWith(["hub-stuck"]));
    }

    [Fact]
    public async Task AFullBucketDoesNotStopTheCopyAndRevocationsGoFirst()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_FULL", maxBytes: 4096);
        await using var peers = new FakePeers { ChunkSize = 64 };
        var nodes = Enumerable.Range(0, 20).Select(i => t.NodeRecord($"n-{i}", $"mailbox{i:D5}aaaaaaaa", Nk2)).ToList();
        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord(), .. nodes, t.Revocation("n-0", "mailbox00000aaaaaaaa", Nk2)]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.True(copier.Counters.Failed > 0, copier.Counters.ToString());
        Assert.Contains((await store.EntriesAsync()), e => e.Record.Type == RecordType.Revocation);
    }

    [Fact]
    public async Task ARecordWhoseSignerArrivesLaterIsOfferedAgain()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_ORDER");
        await using var peers = new FakePeers();
        peers.Serves("hub-b", [t.NodeRecord("node-a", Mb1, Nk1), t.ScopeRecord("hub-self"), t.AdminRecord()]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.Null((await store.StateAsync()).ValidNode("node-a")); // its admin was not known yet
        await copier.RefreshAsync();
        Assert.NotNull((await store.StateAsync()).ValidNode("node-a"));
    }

    [Fact]
    public async Task OnePeerRefreshStopsAfterTheChunkLimit()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_ENDLESS");
        await using var peers = new FakePeers();
        var scope = t.ScopeRecord("hub-self");
        peers.Answers("hub-endless", after => new RosterChunk { Revision = after + 1, More = true, Records = { scope } }.ToByteArray());
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync();
        Assert.Equal(1, copier.Counters.Cut);
        Assert.Equal(RosterCopier.MaxChunks, copier.Counters.Chunks);
        Assert.False(copier.CaughtUpWith(["hub-endless"]));
    }

    [Fact]
    public async Task ARealHubIsCopiedOverWssWithThePeerUser()
    {
        using var ca = new TestCa();
        await using var f = await ApiFixture.StartAsync(secondHub: true, tls: ca);
        var s = f.Scope;
        var peer = TestKey.Create();
        s.Roster = s.Roster with
        {
            Hubs = [LoopbackScope.HubNode, "hub-w"],
            Nodes = s.Roster.Nodes.Select(n => n.Id switch
            {
                LoopbackScope.HubNode => n with { AppUrls = [s.WebSocketUrl] },
                "hub-w" => n with { PeerNatsUser = peer.Public },
                _ => n,
            }).ToList(),
        };
        await File.WriteAllTextAsync(s.HubConfPath, s.Render());
        await new Thalmesh.Hub.Service.SignalReloader(s.Bin, () => s.Hub.Pid).ReloadAsync();
        await Task.Delay(500);

        var kv = new NatsKVContext(new NatsJSContext(s.State));
        var target = new RosterStore(await kv.CreateStoreAsync(new NatsKVConfig("COPY_REAL")), f.Verifier);
        var auth = NATS.Client.Core.NatsAuthOpts.Default with { NKey = peer.Public, Seed = peer.Seed };
        await using var links = new PeerLinks("hub-w", s.Service, () => s.Roster, auth, new PinnedCa(ca.CaFile).Validate);
        var copier = new RosterCopier(LoopbackScope.Scope, links, target, s.Service, TimeProvider.System, _ => { });
        await copier.RefreshAsync();
        var source = await f.Roster.EntriesAsync();
        Assert.Equal(source.Count, (await target.EntriesAsync()).Count);
        Assert.Equal(
            (await f.Roster.StateAsync()).ValidNodes().Select(n => n.NodeId),
            (await target.StateAsync()).ValidNodes().Select(n => n.NodeId));
        Assert.True(copier.CaughtUpWith([LoopbackScope.HubNode]));
    }

    internal static RosterCopier Copier(ApiFixture f, IPeerRequests peers, RosterStore store, TimeProvider? clock = null) =>
        new(LoopbackScope.Scope, peers, store, f.Scope.Service, clock ?? new FakeTimeProvider(DateTimeOffset.UtcNow), _ => { });

    internal static async Task<(TestRoster T, RosterStore Store)> FreshStoreAsync(ApiFixture f, string bucket, long maxBytes = -1)
    {
        var t = new TestRoster(LoopbackScope.Scope);
        var kv = new NatsKVContext(new NatsJSContext(f.Scope.State));
        var store = await kv.CreateStoreAsync(new NatsKVConfig(bucket) { MaxBytes = maxBytes });
        return (t, new RosterStore(store, t.Verifier()));
    }
}
