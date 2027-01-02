using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Agent.Tests.Nats;
using Thalmesh.Agent.Tests.Receive;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// With the hub gone, the local server still answers a no-wait fetch with nothing: that must not count as hearing it.
/// </summary>
[Collection("nats-servers")]
public sealed class GapWaitLostHubTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task The_gap_wait_runs_only_while_the_hub_answers(bool hubGone, int skipped)
    {
        const string mailbox = "mbx0000000000b";
        await using var mesh = await MeshTopology.StartAsync(new Dictionary<string, string> { { "node-b", mailbox } });
        var scope = await mesh.ConnectAsync("node-b", "scope", "_INBOX_" + mailbox);
        var roster = new FakeRoster("scope-a", "node-b").With("node-b", mailbox);
        roster.Hubs = ["h1"];
        var h = new ReceiveHarness();
        h.Receiver.TracksLink = true;
        var puller = new MailboxPuller(roster, ["scope-a"], _ => scope, h.Receiver, x => "hub-" + x, new LoopSupervisorTests.ListLog())
        {
            ProofEvery = TimeSpan.Zero,
        };
        await h.FromBAsync(); // seq 1 never arrives
        var (second, _) = await h.FromBAsync();
        await puller.PullScopeAsync("scope-a", CancellationToken.None);
        await h.HandleAsync(second);
        if (hubGone)
        {
            mesh.Hub.Stop();
        }

        for (var round = 0; round < 8; round++)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(10));
            await puller.PullScopeAsync("scope-a", CancellationToken.None);
            await h.Receiver.TickAsync();
        }

        Assert.Equal(skipped, h.Receiver.Counters.Skipped);
    }
}
