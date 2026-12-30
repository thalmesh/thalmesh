using System.Collections.Concurrent;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Hub.Tests.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// The hubs of one scope in one process: each has its own ROSTER and LEASE store on a real nats-server and the real
/// hub API handler, and reaches the others by a call instead of a connection, which a test can cut. node-a and node-b
/// may hold the role "keeper". A missing nats-server fails the test.
/// </summary>
internal sealed class HubGroup : IAsyncDisposable
{
    public const string Role = "keeper";

    private readonly LoopbackScope nats;
    private readonly ConcurrentDictionary<(string From, string To), bool> cut = new();
    private readonly Dictionary<string, NatsConnection> markers = [];

    private HubGroup(LoopbackScope nats) => this.nats = nats;

    public TestRoster Records { get; } = new(LoopbackScope.Scope);

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public Dictionary<string, HubApiServer> Hubs { get; } = [];

    /// <summary>How far a hub's clock is ahead of the test's.</summary>
    public ConcurrentDictionary<string, TimeSpan> Offsets { get; } = new();

    /// <summary>Hubs (first) that do not have the roster of another one (second) in full.</summary>
    public HashSet<(string Hub, string Of)> Behind { get; } = [];

    public ConcurrentQueue<(string From, string To, string Subject, bool Forwarded)> Calls { get; } = [];

    /// <summary>Starts hubs, each with the hub order its ScopeRecord names.</summary>
    public static async Task<HubGroup> StartAsync(params (string Hub, string[] Order)[] hubs)
    {
        var g = new HubGroup(await LoopbackScope.RequireAsync());
        try
        {
            foreach (var h in hubs.SelectMany(x => x.Order).Distinct())
            {
                g.markers[h] = new NatsConnection(NatsOpts.Default with { Name = h }); // never opened, only tells the hubs apart
            }

            var nodes = g.NodeRecords(hubs.Select(h => h.Hub));
            foreach (var (hub, order) in hubs)
            {
                await g.AddHubAsync(hub, order, nodes);
            }

            return g;
        }
        catch
        {
            await g.DisposeAsync();
            throw;
        }
    }

    /// <summary>Two hubs that agree on the order hub-1, hub-2 and have read each other.</summary>
    public static async Task<HubGroup> StartTwoAsync()
    {
        string[] order = ["hub-1", "hub-2"];
        var g = await StartAsync(("hub-1", order), ("hub-2", order));
        await g.RoundAsync();
        return g;
    }

    /// <summary>One round of every hub.</summary>
    public async Task RoundAsync()
    {
        foreach (var h in Hubs.Values)
        {
            await h.Share!.RefreshAsync();
        }
    }

    /// <summary>Cuts or heals the path between two hubs.</summary>
    public void Cut(string a, string b, bool isCut = true) => cut[(a, b)] = cut[(b, a)] = isCut;

    /// <summary>A lease of the role, renewed now by the test's clock plus an offset.</summary>
    public SignedRecord Lease(string holder, ulong epoch, TimeSpan offset = default) =>
        Records.Lease(Role, holder, epoch, (Clock.GetUtcNow() + offset).ToUnixTimeMilliseconds());

    /// <summary>What the agent of a node behind this hub gets for a put.</summary>
    public async Task<PutResult> PutAsync(string hub, SignedRecord lease) =>
        PutResult.Parser.ParseFrom(await Hubs[hub].HandleAsync(HubApi.LeasePut(LoopbackScope.Scope), lease.ToByteArray(), false, CancellationToken.None));

    /// <summary>The lease a hub gives out, or null.</summary>
    public async Task<SignedRecord?> RecordAsync(string hub)
    {
        var reply = await Hubs[hub].HandleAsync(HubApi.LeaseGet(LoopbackScope.Scope), new LeaseGet { Role = Role }.ToByteArray(), false, CancellationToken.None);
        return reply.Length == 0 ? null : SignedRecord.Parser.ParseFrom(reply);
    }

    /// <summary>Holder and epoch of the lease a hub gives out, or null.</summary>
    public async Task<(string Holder, ulong Epoch)?> HeldAsync(string hub) =>
        await RecordAsync(hub) is { } r && LeaseRecord.Parser.ParseFrom(r.Record) is var l ? (l.HolderNode, l.Epoch) : null;

    public async ValueTask DisposeAsync()
    {
        foreach (var m in markers.Values)
        {
            await m.DisposeAsync();
        }

        await nats.DisposeAsync();
    }

    private List<SignedRecord> NodeRecords(IEnumerable<string> hubs)
    {
        SignedRecord Node(string id, string role) =>
            Records.NodeRecord(id, id.Replace("-", string.Empty, StringComparison.Ordinal).PadRight(16, 'x'), TestKey.Create().Public, role);
        return [.. hubs.Select(h => Node(h, "hub")), Node("node-a", Role), Node("node-b", Role)];
    }

    private async Task AddHubAsync(string hub, string[] order, List<SignedRecord> nodes)
    {
        var kv = new NatsKVContext(new NatsJSContext(nats.State));
        var verifier = Records.Verifier();
        var roster = new RosterStore(await kv.CreateStoreAsync("ROSTER_" + hub), verifier);
        foreach (var r in nodes.Prepend(Records.AdminRecord()).Prepend(Records.ScopeRecord(order)))
        {
            var (v, _) = await roster.PutAsync(r);
            Assert.True(v.Ok, v.Reason);
        }

        var store = new LeaseStore(await kv.CreateStoreAsync("LEASE_" + hub), new HubClock(this, hub));
        var api = Hubs[hub] = new HubApiServer(nats.Service, LoopbackScope.Scope, roster, store, verifier, _ => { });
        api.Share = new RoleLeaseShare(LoopbackScope.Scope, new Links(this, hub, order), () => roster.Published, h => !Behind.Contains((hub, h)), api.MergeLeaseAsync, Clock, _ => { });
    }

    private sealed class HubClock(HubGroup group, string hub) : TimeProvider
    {
        public override long TimestampFrequency => group.Clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => group.Clock.GetUtcNow() + group.Offsets.GetValueOrDefault(hub);

        public override long GetTimestamp() => group.Clock.GetTimestamp();
    }

    private sealed class Links(HubGroup group, string self, string[] order) : IPeerRequests
    {
        public string Self => self;

        public List<(string Hub, List<INatsConnection> Conns)> Targets() =>
            [.. order.Select(h => (h, new List<INatsConnection> { group.markers[h] }))];

        public async Task<byte[]?> RequestAsync(
            List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null)
        {
            var to = ((NatsConnection)conns[0]).Opts.Name;
            if (group.cut.GetValueOrDefault((self, to)) || !group.Hubs.TryGetValue(to, out var hub))
            {
                return null;
            }

            var forwarded = headers?.ContainsKey(RoleLeaseShare.ForwardedHeader) == true;
            group.Calls.Enqueue((self, to, subject, forwarded));
            return await hub.HandleAsync(subject, data, forwarded, ct);
        }
    }
}
