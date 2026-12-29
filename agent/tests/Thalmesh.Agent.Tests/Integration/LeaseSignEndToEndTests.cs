using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>local.v1.ctl.lease.sign through a running agent: the hub client gets its signed lease, others get nothing.</summary>
[Collection("nats-servers")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LeaseSignEndToEndTests
{
    [Fact]
    public async Task TheHubClientGetsASignedLease_AnotherClientGetsNoAnswer()
    {
        using var scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a" }, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await using var mesh = await MeshTopology.StartAsync(new Dictionary<string, string> { ["h1"] = "mbx00000000hub1" });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var rosters = scope.RostersOf("h1", TimeProvider.System);
        var keys = new Dictionary<string, ScopeKeys> { [RealScope.Scope] = ScopeKeys.Load(scope.StateDir("h1"), RealScope.Scope) };
        var runtime = await AgentRuntime.CreateAsync(
            new AgentConnections(await mesh.ConnectAsync("h1", "agentstate"), await mesh.ConnectAsync("h1", "agent"), new Dictionary<string, INatsConnection> { [RealScope.Scope] = await mesh.ConnectAsync("h1", "scope", "_INBOX_mbx00000000hub1") }),
            rosters,
            new IdentityEnvelopeCrypto(rosters, keys),
            TimeProvider.System,
            new AgentRuntimeOptions { Scopes = [RealScope.Scope] },
            new StderrAgentLog(),
            cts.Token);
        runtime.AddLocalHandler(new LeaseSignService(rosters, keys, new Dictionary<string, string> { [RealScope.Scope] = "h1" }, TimeProvider.System).Handler);
        _ = Task.Run(() => runtime.RunAsync(cts.Token), cts.Token);

        var request = new LeaseRecord { Scope = RealScope.Scope, Role = "hub", HolderNode = "h1", Epoch = 1 }.ToByteArray();
        var hub = await mesh.ConnectAsync("h1", "hub", "_INBOX_hub");
        NatsMsg<byte[]> reply = default;
        for (var i = 0; i < 50 && reply.Data is null; i++)
        {
            try
            {
                reply = await hub.RequestAsync<byte[], byte[]>("local.v1.ctl.lease.sign", request, replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(2) });
            }
            catch (NatsNoRespondersException)
            {
                await Task.Delay(100);
            }
        }

        Assert.True(rosters.Verified(RealScope.Scope)!.TryVerifyLease(SignedRecord.Parser.ParseFrom(reply.Data), out var lease));
        Assert.Equal(("hub", "h1"), (lease.Role, lease.HolderNode));

        var host = await mesh.ConnectAsync("h1", "host", "_INBOX_host");
        await Assert.ThrowsAnyAsync<NatsException>(() => host.RequestAsync<byte[], byte[]>("local.v1.ctl.lease.sign", request, replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(2) }).AsTask());
        Assert.Equal(1, runtime.Bridge.Refused);
        await cts.CancelAsync();
    }
}
