using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Send;
using Thalmesh.Agent.Storage;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Agent.Tests.Outbox;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>
/// node-a receives in scope scope-a (mailbox mbx0000000000a). Envelopes from node-b are built with node-b's own
/// factory, so they look exactly like what node-b's agent sends. Restart() keeps every bucket.
/// </summary>
internal sealed class ReceiveHarness
{
    public const string Subject = "scope-a.node.mbx0000000000a.in";

    private readonly FakeRoster senderRoster;
    private readonly EnvelopeFactory senderFactory;

    public ReceiveHarness()
    {
        Roster = new FakeRoster("scope-a", "node-a").With("node-a", "mbx0000000000a").With("node-b", "mbx0000000000b");
        senderRoster = new FakeRoster("scope-a", "node-b").With("node-a", "mbx0000000000a").With("node-b", "mbx0000000000b");
        Crypto = new PlainCrypto("node-a");
        Crypto.OwnKeys.Add(Convert.ToHexStringLower(FakeRoster.KeyIdOf("scope-a", "node-a")));
        senderFactory = new EnvelopeFactory(senderRoster, new PlainCrypto("node-b"), new SendCounter(new MemoryKvBucket("SEQ")), Clock);
        Inbox = new LostReplyBucket(InboxBucket);
        Outbox = new OutboxSender(new OutboxStore(OutboxBucket), AckPublisher, Clock);
        Receiver = NewReceiver();
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public FakeRoster Roster { get; }

    public PlainCrypto Crypto { get; }

    public FakeDelivery Delivery { get; } = new();

    public FakePublisher AckPublisher { get; } = new();

    public MemoryKvBucket InboxBucket { get; } = new("INBOX");

    /// <summary>INBOX as the receiver sees it.</summary>
    public LostReplyBucket Inbox { get; }

    public MemoryKvBucket LanesBucket { get; } = new("LANES");

    public MemoryKvBucket OutboxBucket { get; } = new("OUTBOX");

    public OutboxSender Outbox { get; }

    public MailReceiver Receiver { get; private set; }

    public void Restart() => Receiver = NewReceiver();

    /// <summary>An envelope from node-b to node-a on lane (ordered unless unordered), as node-b would seal it.</summary>
    public async Task<(byte[] Bytes, Body Body)> FromBAsync(string lane = "main", bool unordered = false, Action<Body>? tweak = null)
    {
        var body = new Body
        {
            Kind = "assistant.note",
            Lane = lane,
            Unordered = unordered,
            Destination = new Destination { Mailbox = "mbx0000000000a" },
            Payload = new AssistantNote { Text = "check" }.ToByteString(),
        };
        var (entry, reply) = await senderFactory.CreateAsync(new SendRequest("scope-a", body.Kind, body));
        Assert.Equal(SendState.Queued, reply.State);
        var envelope = Envelope.Parser.ParseFrom(entry!.Envelope);
        var sealedBody = Body.Parser.ParseFrom(SignedBody.Parser.ParseFrom(envelope.Payload.Ciphertext).Body);
        if (tweak is not null)
        {
            tweak(sealedBody);
            envelope = Reseal(envelope, sealedBody);
        }

        return (envelope.ToByteArray(), sealedBody);
    }

    public Task<ReceiveOutcome> HandleAsync(byte[] bytes, string subject = Subject) => Receiver.HandleAsync(subject, bytes);

    public async Task TickAsync(TimeSpan by)
    {
        Clock.Advance(by);
        await Receiver.TickAsync();
    }

    /// <summary>The envelope ids acked to node-b so far, per published ack.</summary>
    public List<List<string>> AcksToB() => [.. AckPublisher.Sent
        .Where(s => s.Subject == "scope-a.node.mbx0000000000b.in")
        .Select(s => Envelope.Parser.ParseFrom(s.Envelope))
        .Select(e => Body.Parser.ParseFrom(SignedBody.Parser.ParseFrom(e.Payload.Ciphertext).Body))
        .Select(b => DeliveryAck.Parser.ParseFrom(b.Payload).EnvelopeIds.Select(id => Convert.ToHexStringLower(id.Span)).ToList())];

    public static string Hex(Body body) => Convert.ToHexStringLower(body.EnvelopeId.Span);

    private static Envelope Reseal(Envelope envelope, Body body)
    {
        var signed = SignedBody.Parser.ParseFrom(envelope.Payload.Ciphertext);
        signed.Body = body.ToByteString();
        var copy = envelope.Clone();
        copy.Payload.Ciphertext = signed.ToByteString();
        copy.Header.EnvelopeId = body.EnvelopeId;
        copy.Header.Scope = body.Scope;
        copy.Header.Once = body.Once;
        return copy;
    }

    private MailReceiver NewReceiver() => new(
        Roster,
        Crypto,
        new InboxStore(Inbox),
        new LaneStore(LanesBucket),
        Delivery,
        new AckBatcher(new EnvelopeFactory(Roster, Crypto, new SendCounter(new MemoryKvBucket("SEQ")), Clock), AckPublisher, Clock),
        Outbox,
        Clock);
}
