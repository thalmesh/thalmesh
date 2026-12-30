using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Host;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Role mail on real nats-servers: node-b's client takes the role, node-a sends to the role, node-b's agent pulls the
/// role's mailbox and acks, and node-a accepts the ack because node-b holds the role.
/// </summary>
[Collection("nats-servers")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RoleMailEndToEndTests
{
    private const string Role = "dispatcher";
    private static readonly Dictionary<string, string> Mailboxes = new() { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" };

    [Fact]
    public async Task MailToARole_ReachesItsHolderAndIsAcked()
    {
        using var scope = new RealScope(Mailboxes, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), new Dictionary<string, string[]> { ["node-b"] = [Role] });
        await using var mesh = await MeshTopology.StartAsync(Mailboxes, Role);
        await using var hub = await HubLeaseResponder.StartAsync(mesh.Hub.Url);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var permissions = new TaskCompletionSource();
        var a = await StartAgentAsync(mesh, scope, "node-a", Task.CompletedTask, cts.Token);
        await StartAgentAsync(mesh, scope, "node-b", permissions.Task, cts.Token);
        var sender = await mesh.ConnectAsync("node-a", "host", "_INBOX_host");
        var holder = await mesh.ConnectAsync("node-b", "host", "_INBOX_host");

        // Before the permissions are in force nobody serves role.hold.
        Assert.Equal(Proto.RoleLeaseState.None, (await LeaseAsync(sender)).State);
        Assert.Equal("no holder for role", (await SendAsync(sender)).Reason);
        await Assert.ThrowsAsync<NatsNoRespondersException>(() => HoldAsync(holder));

        permissions.SetResult();
        Proto.RoleHoldResult? held = null;
        await Until(async () => (held = await TryHoldAsync(holder)) is not null, "role.hold served");
        Assert.Equal((Proto.RoleHoldOutcome.Held, 1UL), (held!.Outcome, held.Epoch));
        var lease = await LeaseAsync(sender);
        Assert.Equal((Proto.RoleLeaseState.Held, "node-b", 1UL, held.RenewedAtUnixMs), (lease.State, lease.HolderNode, lease.Epoch, lease.RenewedAtUnixMs));

        Assert.Equal(Proto.SendState.Queued, (await SendAsync(sender)).State);
        var delivered = await ReceiveAsync(holder, cts.Token);
        Assert.Equal(("node-a", Role), (delivered.Node, delivered.Destination.Role));
        await Until(async () => (await a.Outbox.StatusAsync()).Total == 0, "the ack of the role's holder");
        await cts.CancelAsync();
    }

    private static async Task<AgentRuntime> StartAgentAsync(MeshTopology mesh, RealScope scope, string node, Task permissions, CancellationToken ct)
    {
        var agent = await mesh.ConnectAsync(node, "agentstate");
        var connections = new AgentConnections(agent, await mesh.ConnectAsync(node, "agent"), new Dictionary<string, INatsConnection> { [RealScope.Scope] = await mesh.ConnectAsync(node, "scope", "_INBOX_" + Mailboxes[node]) });
        var source = new FileRosterSource(scope.StateDir(node));
        var book = new LeaseBook(await NodeStorage.OpenLeasesAsync(new NatsJSContext(agent), ct), TimeProvider.System, w => Assert.Fail(w));
        var rosters = new IdentityRosters([new RosterScope(scope.Root, node)], source, TimeProvider.System, book.HolderOf);
        rosters.ReloadAll();
        var keys = new Dictionary<string, ScopeKeys> { [RealScope.Scope] = ScopeKeys.Load(scope.StateDir(node), RealScope.Scope) };
        var id = new IdentityParts(rosters, new IdentityEnvelopeCrypto(rosters, keys), keys);
        var runtime = await AgentRuntime.CreateAsync(connections, rosters, id.Crypto, TimeProvider.System, new AgentRuntimeOptions { Scopes = [RealScope.Scope], PassEvery = TimeSpan.FromMilliseconds(200) }, new StderrAgentLog(), ct);
        await RoleLeaseBinding.AttachAsync(runtime, node, connections.Scopes, id, book, [new RoleGrant(RealScope.Scope, Role)], t => permissions.WaitAsync(t), TimeProvider.System, ct);
        _ = Task.Run(() => runtime.RunAsync(ct), ct);
        var host = await mesh.ConnectAsync(node, "host", "_INBOX_host");
        await Until(async () => await AnswersAsync(host), node + " serves lease.get");
        return runtime;
    }

    private static async Task<bool> AnswersAsync(NatsConnection host)
    {
        try
        {
            await LeaseAsync(host);
            return true;
        }
        catch (NatsNoRespondersException)
        {
            return false;
        }
    }

    private static async Task<Proto.RoleLease> LeaseAsync(NatsConnection host) => Proto.RoleLease.Parser.ParseFrom(
        (await host.RequestAsync<byte[], byte[]>("local.v1.ctl.lease.get", new Proto.RoleLeaseQuery { Scope = RealScope.Scope, Role = Role }.ToByteArray())).Data);

    private static async Task<Proto.RoleHoldResult> HoldAsync(NatsConnection host) => Proto.RoleHoldResult.Parser.ParseFrom(
        (await host.RequestAsync<byte[], byte[]>("local.v1.ctl.role.hold.scope-a." + Role, new Proto.RoleHold { Epoch = 0 }.ToByteArray())).Data);

    private static async Task<Proto.RoleHoldResult?> TryHoldAsync(NatsConnection host)
    {
        try
        {
            return await HoldAsync(host);
        }
        catch (NatsNoRespondersException)
        {
            return null;
        }
    }

    private static async Task<Proto.SendResult> SendAsync(NatsConnection host)
    {
        var body = new Body { Kind = "assistant.note", Lane = "main", Destination = new Destination { Role = Role }, Payload = new AssistantNote { Text = "to the role" }.ToByteString() };
        return Proto.SendResult.Parser.ParseFrom((await host.RequestAsync<byte[], byte[]>("local.v1.out.scope-a.assistant.note", body.ToByteArray())).Data);
    }

    private static async Task<Body> ReceiveAsync(NatsConnection host, CancellationToken ct)
    {
        var consumer = await LocalInConsumer.CreateAsync(new NatsJSContext(host), new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit }, ct);
        for (var i = 0; i < 20; i++)
        {
            await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 1, Expires = TimeSpan.FromSeconds(1) }, NatsRawSerializer<byte[]>.Default, ct))
            {
                await msg.AckAsync(cancellationToken: ct);
                return Body.Parser.ParseFrom(msg.Data);
            }
        }

        throw new TimeoutException("nothing in LOCAL_IN");
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("waited for " + what);
    }
}
