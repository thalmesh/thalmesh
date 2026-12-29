using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Agent.Tests.Nats;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>A failure in the middle of a pulled batch still flushes the e2e acks and acks what was handled before it.</summary>
[Collection("nats-servers")]
public sealed class MailboxPullerPartialBatchTests
{
    private const string Mailbox = "mbx0000000000b";

    [Fact]
    public async Task AFailureMidBatch_FlushesAndAcksOnlyTheMessagesHandledBeforeIt()
    {
        await using var mesh = await MeshTopology.StartAsync(new Dictionary<string, string> { ["node-b"] = Mailbox });
        var scope = await mesh.ConnectAsync("node-b", "scope", "_INBOX_" + Mailbox);
        var hubJs = new NatsJSContext(scope, new NatsJSOpts(scope.Opts, domain: "hub-h1"));
        for (var i = 1; i <= 3; i++)
        {
            await hubJs.PublishAsync("scope-a.node." + Mailbox + ".in", new byte[] { (byte)i }, NatsRawSerializer<byte[]>.Default, new NatsJSPubOpts { MsgId = "m" + i });
        }

        var roster = new FakeRoster("scope-a", "node-b").With("node-b", Mailbox);
        roster.Hubs = ["h1"];
        var handler = new FailingHandler(failOn: 2);
        var log = new LoopSupervisorTests.ListLog();
        var puller = new MailboxPuller(roster, ["scope-a"], _ => scope, handler, h => "hub-" + h, log);

        Assert.Equal(0, await puller.PullScopeAsync("scope-a", CancellationToken.None));
        Assert.Equal([1], handler.Handled);
        Assert.Equal(1, handler.Flushes);
        Assert.Single(log.Lines);
        Assert.Equal(1L, puller.Failures["scope-a"]);

        var consumer = await hubJs.GetConsumerAsync("MAIL", "mb-" + Mailbox);
        Assert.Equal(1UL, consumer.Info.AckFloor.StreamSeq);
        Assert.Equal(2, consumer.Info.NumAckPending);
    }

    private sealed class FailingHandler(int failOn) : IMailHandler
    {
        public List<int> Handled { get; } = [];

        public int Flushes { get; private set; }

        public Task<ReceiveOutcome> HandleAsync(string subject, byte[] data, CancellationToken ct = default)
        {
            if (data[0] == failOn)
            {
                throw new IOException("store failed");
            }

            Handled.Add(data[0]);
            return Task.FromResult(ReceiveOutcome.Filed);
        }

        public Task FlushAcksAsync(CancellationToken ct = default)
        {
            Flushes++;
            return Task.CompletedTask;
        }
    }
}
