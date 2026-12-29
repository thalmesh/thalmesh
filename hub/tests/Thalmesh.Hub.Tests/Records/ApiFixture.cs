using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Messaging.V1;
using HubKind = Thalmesh.Hub.Roster.DeviceKind;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// A loopback hub serving the hub API, its ROSTER seeded with a signed scope, admin and node records. node-n reaches
/// it through its own leaf server, app-1 over WebSocket. A missing nats-server fails the test.
/// </summary>
internal sealed class ApiFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private Task run = Task.CompletedTask;

    private ApiFixture(LoopbackScope s)
    {
        Scope = s;
    }

    public LoopbackScope Scope { get; }

    public TestRoster Records { get; } = new(LoopbackScope.Scope);

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public HubApiServer Server { get; private set; } = null!;

    public RosterStore Roster { get; private set; } = null!;

    public RecordVerifier Verifier { get; private set; } = null!;

    public NatsConnection Node { get; private set; } = null!;

    public NatsConnection App { get; private set; } = null!;

    public static async Task<ApiFixture> StartAsync(bool secondHub = false, TestCa? tls = null)
    {
        (string, string, string[])[] nodes =
        [
            ("node-n", HubKind.Node, ["assistant"]),
            ("node-v", HubKind.Node, ["assistant"]),
            ("app-1", HubKind.App, []),
        ];
        var s = await LoopbackScope.RequireAsync(tls, secondHub ? [.. nodes, ("hub-w", HubKind.Node, ["hub"])] : nodes);
        var f = new ApiFixture(s);
        try
        {
            await f.InitAsync();
            return f;
        }
        catch
        {
            await f.DisposeAsync(); // a failed start leaves no nats-server behind
            throw;
        }
    }

    private async Task InitAsync()
    {
        var f = this;
        var s = Scope;
        var kv = new NatsKVContext(new NatsJSContext(s.State));
        var verifier = f.Verifier = f.Records.Verifier();
        f.Roster = new RosterStore(await kv.GetStoreAsync(HubBuckets.Roster), verifier);
        var lease = new LeaseStore(await kv.GetStoreAsync(HubBuckets.Lease), f.Clock);
        foreach (var r in f.SeedRecords())
        {
            var (v, outcome) = await f.Roster.PutAsync(r);
            Assert.True(v.Ok && outcome == PutOutcome.Stored, v.Reason);
        }

        f.Server = new HubApiServer(s.Service, LoopbackScope.Scope, f.Roster, lease, verifier, _ => { });
        var ready = new TaskCompletionSource();
        f.run = f.Server.RunAsync(ready, f.stop.Token);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var (url, agent) = await s.StartNodeServerAsync("node-n");
        await s.WaitLeafAsync("node-n");
        f.Node = await s.ConnectAgentAsync(url, agent, "node-n");
        f.App = await s.ConnectAsUserAsync("app-1", s.WebSocketUrl);
    }

    /// <summary>Sends a request and decodes the PutResult.</summary>
    public static async Task<PutResult> PutAsync(NatsConnection c, string subject, SignedRecord r)
    {
        var reply = await c.RequestAsync<byte[], byte[]>(subject, r.ToByteArray(), replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(5) });
        return PutResult.Parser.ParseFrom(reply.Data);
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await run;
        await Scope.DisposeAsync();
    }

    private IEnumerable<SignedRecord> SeedRecords()
    {
        yield return Records.ScopeRecord(LoopbackScope.HubNode);
        yield return Records.AdminRecord();
        foreach (var n in Scope.Roster.Nodes)
        {
            var kind = n.Kind == HubKind.App ? DeviceKind.App : DeviceKind.Node;
            yield return Records.NodeRecord(n.Id, kind, n.Mailbox, n.NKey, [.. n.Roles]);
        }
    }
}
