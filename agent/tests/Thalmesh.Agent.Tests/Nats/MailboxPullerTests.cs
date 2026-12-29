using NATS.Client.Core;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Agent.Tests.Receive;

namespace Thalmesh.Agent.Tests.Nats;

/// <summary>A hub that stays away is logged once, not on every pull round.</summary>
public sealed class MailboxPullerTests
{
    [Fact]
    public async Task AFailingConsumer_IsLoggedOncePerFailure()
    {
        var log = new LoopSupervisorTests.ListLog();
        var roster = new FakeRoster("scope-a", "node-a").With("node-a", "mbx0000000000a");
        roster.Hubs = ["h1", "h2"];
        var receiver = new ReceiveHarness().Receiver;
        var puller = new MailboxPuller(roster, ["scope-a"], _ => throw new NatsException("hub away"), receiver, h => "hub-" + h, log);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(0, await puller.PullScopeAsync("scope-a", CancellationToken.None));
        }

        Assert.Equal(2, log.Lines.Count);
        Assert.Contains(log.Lines, l => l.StartsWith("pull scope-a/h1/mb-mbx0000000000a", StringComparison.Ordinal));
        Assert.Contains(log.Lines, l => l.StartsWith("pull scope-a/h2/mb-mbx0000000000a", StringComparison.Ordinal));
    }
}
