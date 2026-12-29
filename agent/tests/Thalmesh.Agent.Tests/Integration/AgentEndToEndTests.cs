using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Two agents on real nats-servers (loopback): a local client on node-a sends, the envelope travels through the
/// hub's MAIL, node-b's agent files it into LOCAL_IN where node-b's client reads it, and node-b's ack empties
/// node-a's outbox. Also the agent's own safety on a real server: reply rule, bucket isolation, purge, rollup off.
/// Seal and open are the test stand-in (step 3's library is not in yet).
/// </summary>
[Collection("nats-servers")]
public sealed class AgentEndToEndTests
{
    private const string Scope = "scope-a";
    private const string MailboxA = "mbx0000000000a";
    private const string MailboxB = "mbx0000000000b";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task ANoteFromAReachesBsHandlersAndBsAckEmptiesAsOutbox()
    {
        await using var mesh = await MeshTopology.StartAsync(new Dictionary<string, string> { ["node-a"] = MailboxA, ["node-b"] = MailboxB });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var hostA = await mesh.ConnectAsync("node-a", "host", "_INBOX_host");
        var events = await EventLog.SubscribeAsync(hostA, "local.v1.evt.delivery." + Scope, cts.Token);
        var a = await StartAgentAsync(mesh, "node-a", MailboxA, cts.Token);
        var b = await StartAgentAsync(mesh, "node-b", MailboxB, cts.Token);

        var reply = await SendNoteAsync(hostA, "check", "host-1-1");
        Assert.Equal(Proto.SendState.Queued, reply.State);
        Assert.Equal(1UL, reply.Seq);
        var repeat = await SendNoteAsync(hostA, "check again", "host-1-1");
        Assert.Equal(reply.EnvelopeId, repeat.EnvelopeId);

        var delivered = await ReadLocalInAsync(await mesh.ConnectAsync("node-b", "host", "_INBOX_host"), cts.Token);
        Assert.Equal(("node-a", "check", reply.EnvelopeId), (delivered.Node, AssistantNote.Parser.ParseFrom(delivered.Payload).Text, delivered.EnvelopeId));

        await Until(async () => (await a.Outbox.StatusAsync()).Total == 0, "node-a's outbox to empty");
        await Until(() => Task.FromResult(events.Snapshot().Contains(Proto.EnvelopePhase.Acked)), "an ACKED delivery event");
        Assert.Equal([Proto.EnvelopePhase.Published, Proto.EnvelopePhase.Acked], events.Snapshot());
        Assert.Equal(1, b.Receiver.Counters.Filed);
        Assert.Empty(a.LoopFailures);
        await cts.CancelAsync();
    }

    [Fact]
    public async Task TheAgentAnswersOnlyInboxReplySubjectsAndItsBucketsAreOutOfLocalReach()
    {
        await using var mesh = await MeshTopology.StartAsync(new Dictionary<string, string> { ["node-a"] = MailboxA });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var a = await StartAgentAsync(mesh, "node-a", MailboxA, cts.Token);
        var host = await mesh.ConnectAsync("node-a", "host", "_INBOX_host");
        await SendNoteAsync(host, "check", null);

        // A request whose reply subject is not an inbox gets no answer at all.
        var trap = await host.SubscribeCoreAsync<byte[]>("$KV.OUTBOX_SEQ.scope-a.main");
        await host.PublishAsync("local.v1.out.scope-a.assistant.note", Note("x").ToByteArray(), replyTo: "$KV.OUTBOX_SEQ.scope-a.main");
        await Until(() => Task.FromResult(a.Bridge.Refused == 1), "the request to be refused");
        Assert.False(trap.Msgs.TryRead(out _));

        // The agent's buckets live in AGENT: the LOCAL account has no such streams.
        var localJs = new NatsJSContext(host);
        await Assert.ThrowsAnyAsync<NatsJSApiException>(() => localJs.GetStreamAsync("KV_OUTBOX").AsTask());
        await Assert.ThrowsAnyAsync<NatsJSApiException>(() => localJs.GetStreamAsync("KV_OUTBOX_SEQ").AsTask());

        // In AGENT: rollups are off, and a settled OUTBOX entry leaves no message behind.
        var agentJs = new NatsJSContext(await mesh.ConnectAsync("node-a", "agentstate"));
        var outbox = await agentJs.GetStreamAsync("KV_OUTBOX");
        Assert.False(outbox.Info.Config.AllowRollupHdrs);
        var entry = (await a.Outbox.EntriesAsync()).Single();
        await a.Outbox.DropAddressedToAsync(Scope, "node-b", "test");
        await outbox.RefreshAsync();
        Assert.Equal(0L, outbox.Info.State.Messages);
        Assert.NotNull(entry);
        await cts.CancelAsync();
    }

    private static async Task<AgentRuntime> StartAgentAsync(MeshTopology mesh, string node, string mailbox, CancellationToken ct)
    {
        var roster = new FakeRoster(Scope, node).With("node-a", MailboxA).With("node-b", MailboxB);
        roster.Hubs = ["h1"];
        var crypto = new PlainCrypto(node);
        crypto.OwnKeys.Add(Convert.ToHexStringLower(FakeRoster.KeyIdOf(Scope, node)));
        var connections = new AgentConnections(
            await mesh.ConnectAsync(node, "agentstate"),
            await mesh.ConnectAsync(node, "agent"),
            new Dictionary<string, INatsConnection> { [Scope] = await mesh.ConnectAsync(node, "scope", "_INBOX_" + mailbox) });
        var runtime = await AgentRuntime.CreateAsync(
            connections,
            roster,
            crypto,
            TimeProvider.System,
            new AgentRuntimeOptions { Scopes = [Scope], PassEvery = TimeSpan.FromMilliseconds(200) },
            new StderrAgentLog(),
            ct);
        _ = Task.Run(() => runtime.RunAsync(ct), ct);
        return runtime;
    }

    private static Body Note(string text) => new()
    {
        Kind = "assistant.note",
        Lane = "main",
        Destination = new Destination { Mailbox = MailboxB },
        Payload = new AssistantNote { Text = text }.ToByteString(),
    };

    private static async Task<Proto.SendResult> SendNoteAsync(NatsConnection host, string text, string? key)
    {
        var headers = key is null ? null : new NatsHeaders { [LocalBridge.IdempotencyHeader] = key };
        NatsMsg<byte[]> reply = default;
        for (var i = 0; i < 50 && reply.Data is null; i++)
        {
            try
            {
                reply = await host.RequestAsync<byte[], byte[]>("local.v1.out." + Scope + ".assistant.note", Note(text).ToByteArray(), headers, replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(3) });
            }
            catch (NatsNoRespondersException)
            {
                await Task.Delay(100);
            }
        }

        return Proto.SendResult.Parser.ParseFrom(reply.Data);
    }

    private static async Task<Body> ReadLocalInAsync(NatsConnection host, CancellationToken ct)
    {
        var js = new NatsJSContext(host);
        var consumer = await js.CreateOrUpdateConsumerAsync("LOCAL_IN", new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit }, ct);
        var deadline = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < deadline)
        {
            await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 1, Expires = TimeSpan.FromSeconds(1) }, NatsRawSerializer<byte[]>.Default, ct))
            {
                await msg.AckAsync(cancellationToken: ct);
                Assert.Equal("local.v1.in." + Scope + ".assistant.note", msg.Subject);
                return Body.Parser.ParseFrom(msg.Data);
            }
        }

        throw new TimeoutException("nothing reached node-b's LOCAL_IN");
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < deadline)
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
