using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Send;
using Thalmesh.Agent.Storage;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Agent.Tests.Outbox;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// The agent's send and receive with step 3's real seal and open and verified rosters: node-b seals a note to
/// node-a, node-a opens, files, delivers and acks it, and node-a's sealed ack empties node-b's outbox.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RealCryptoTests : IDisposable
{
    private const string MailboxA = "mbx0000000000a";
    private const string MailboxB = "mbx0000000000b";
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;

    public RealCryptoTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = MailboxA, ["node-b"] = MailboxB }, clock.GetUtcNow().ToUnixTimeMilliseconds());
    }

    public void Dispose() => scope.Dispose();

    [Fact]
    public async Task ANoteSealedByBIsOpenedFiledAndAckedByA_AndTheAckEmptiesBsOutbox()
    {
        var a = Side("node-a");
        var b = Side("node-b");
        var (entry, reply) = await b.Factory.CreateAsync(new SendRequest(RealScope.Scope, "assistant.note", Note()));
        Assert.Equal(SendState.Queued, reply.State);
        Assert.True(await b.Outbox.AddAsync(entry!));

        Assert.Equal(ReceiveOutcome.Filed, await a.Receiver.HandleAsync(entry!.Subject, entry.Envelope));
        Assert.Equal(("node-b", "check"), (a.Delivery.Delivered.Single().Node, AssistantNote.Parser.ParseFrom(a.Delivery.Delivered[0].Payload).Text));

        await a.Receiver.FlushAcksAsync();
        var ack = a.Publisher.Sent.Single();
        Assert.Equal("scope-a.node." + MailboxB + ".in", ack.Subject);
        Assert.Equal(ReceiveOutcome.Ack, await b.Receiver.HandleAsync(ack.Subject, ack.Envelope));
        Assert.Equal(0, (await b.Outbox.StatusAsync()).Total);
    }

    [Fact]
    public async Task ATamperedEnvelope_IsDroppedByRule3()
    {
        var a = Side("node-a");
        var entry = await SealToAAsync(Side("node-b"));
        var envelope = Envelope.Parser.ParseFrom(entry.Envelope);
        envelope.Payload.Ciphertext = ByteString.CopyFrom(envelope.Payload.Ciphertext.Select(x => (byte)(x ^ 1)).ToArray());

        Assert.Equal(ReceiveOutcome.Dropped, await a.Receiver.HandleAsync(entry.Subject, envelope.ToByteArray()));
        Assert.Equal(1, a.Receiver.Counters.Dropped["rule 3"]);
    }

    [Fact]
    public async Task ASignerRevokedInTheReceiversRoster_IsDroppedByRule4()
    {
        var entry = await SealToAAsync(Side("node-b"));
        scope.Revoke("node-b", "node-a");
        var a = Side("node-a", expectAllValid: false);

        Assert.Equal(ReceiveOutcome.Dropped, await a.Receiver.HandleAsync(entry.Subject, entry.Envelope));
        Assert.Equal(1, a.Receiver.Counters.Dropped["rule 4"]);
    }

    [Fact]
    public async Task AnEnvelopeForAnotherNode_DoesNotOpen()
    {
        var entry = await SealToAAsync(Side("node-b"));
        var b = Side("node-b");
        Assert.Equal(ReceiveOutcome.Dropped, await b.Receiver.HandleAsync("scope-a.node." + MailboxB + ".in", entry.Envelope));
        Assert.Equal(0, b.Receiver.Counters.Filed);
    }

    private static Body Note() => new()
    {
        Kind = "assistant.note",
        Lane = "main",
        Destination = new Destination { Mailbox = MailboxA },
        Payload = new AssistantNote { Text = "check" }.ToByteString(),
    };

    private static async Task<OutboxEntry> SealToAAsync(NodeSide b) =>
        (await b.Factory.CreateAsync(new SendRequest(RealScope.Scope, "assistant.note", Note()))).Entry!;

    private NodeSide Side(string node, bool expectAllValid = true)
    {
        var rosters = scope.RostersOf(node, clock, expectAllValid);
        var crypto = scope.CryptoOf(node, rosters);
        var publisher = new FakePublisher();
        var outbox = new OutboxSender(new OutboxStore(new MemoryKvBucket("OUTBOX")), publisher, new Thalmesh.Agent.Identity.RosterAckAuthority(rosters), clock);
        var factory = new EnvelopeFactory(rosters, crypto, new SendCounter(new MemoryKvBucket("OUTBOX_SEQ")), clock);
        var delivery = new FakeDelivery();
        var receiver = new MailReceiver(rosters, crypto, new InboxStore(new MemoryKvBucket("INBOX")), new LaneStore(new MemoryKvBucket("LANES")), delivery, new AckBatcher(factory, publisher, clock), outbox, clock);
        return new NodeSide(factory, outbox, receiver, delivery, publisher);
    }

    private sealed record NodeSide(EnvelopeFactory Factory, OutboxSender Outbox, MailReceiver Receiver, FakeDelivery Delivery, FakePublisher Publisher);
}
