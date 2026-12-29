using NATS.Client.Core;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Tests.Fakes;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>local.v1.ctl.status reports failed mailbox pulls per scope (a hub that never answers).</summary>
[Collection("nats-servers")]
public sealed class StatusEndToEndTests
{
    [Fact]
    public async Task PullsFromAHubThatIsAway_AreCountedInTheStatus()
    {
        await using var mesh = await MeshTopology.StartAsync(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a" });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var roster = new FakeRoster("scope-a", "node-a").With("node-a", "mbx0000000000a");
        roster.Hubs = ["h1", "h9"];
        var runtime = await AgentRuntime.CreateAsync(
            new AgentConnections(await mesh.ConnectAsync("node-a", "agentstate"), await mesh.ConnectAsync("node-a", "agent"), new Dictionary<string, INatsConnection> { ["scope-a"] = await mesh.ConnectAsync("node-a", "scope", "_INBOX_mbx0000000000a") }),
            roster,
            new PlainCrypto("node-a"),
            TimeProvider.System,
            new AgentRuntimeOptions { Scopes = ["scope-a"], PassEvery = TimeSpan.FromMilliseconds(200) },
            new StderrAgentLog(),
            cts.Token);
        _ = Task.Run(() => runtime.RunAsync(cts.Token), cts.Token);

        var host = await mesh.ConnectAsync("node-a", "host", "_INBOX_host");
        ulong failures = 0;
        for (var i = 0; i < 100 && failures == 0; i++)
        {
            await Task.Delay(200);
            try
            {
                var reply = await host.RequestAsync<byte[], byte[]>("local.v1.ctl.status", [], replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(2) });
                failures = Proto.AgentStatus.Parser.ParseFrom(reply.Data).Scopes.Single(s => s.Scope == "scope-a").PullFailures;
            }
            catch (NatsNoRespondersException)
            {
            }
        }

        Assert.True(failures > 0);
        Assert.True(runtime.PullFailures["scope-a"] >= (long)failures);
        await cts.CancelAsync();
    }
}
