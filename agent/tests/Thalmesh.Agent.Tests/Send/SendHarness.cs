using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Send;
using Thalmesh.Agent.Storage;
using Thalmesh.Agent.Tests.Fakes;
using Thalmesh.Agent.Tests.Outbox;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Send;

/// <summary>node-a sending in scope scope-a to node-b (mailbox mbx0000000000b); work is a second scope.</summary>
internal sealed class SendHarness
{
    public const string MailboxB = "mbx0000000000b";

    public SendHarness()
    {
        Roster = new FakeRoster("scope-a", "node-a").With("node-a", "mbx0000000000a").With("node-b", MailboxB);
        Work = new FakeRoster("work", "node-a").With("node-a", "mbx00000000wka").With("node-c", "mbx00000000wkc");
        Roster.Others["work"] = Work;
        Crypto = new PlainCrypto("node-a");
        Outbox = new OutboxSender(
            new OutboxStore(OutboxBucket), new FakePublisher(), Clock, idempotency: new IdempotencyStore(IdemBucket));
        Factory = new EnvelopeFactory(Roster, Crypto, new SendCounter(SeqBucket), Clock);
        Service = new SendService(Factory, Outbox, new IdempotencyStore(IdemBucket));
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 30, TimeSpan.Zero));

    public FakeRoster Roster { get; }

    public FakeRoster Work { get; }

    public PlainCrypto Crypto { get; }

    public MemoryKvBucket OutboxBucket { get; } = new("OUTBOX");

    public MemoryKvBucket SeqBucket { get; } = new("OUTBOX_SEQ");

    public MemoryKvBucket IdemBucket { get; } = new("OUTBOX_IDEM");

    public OutboxSender Outbox { get; }

    public EnvelopeFactory Factory { get; }

    public SendService Service { get; }

    public long Now => Clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>An assistant.note Body to node-b's mailbox on lane main.</summary>
    public static Body Note(string text = "check", string lane = "main", string mailbox = MailboxB) => new()
    {
        Kind = "assistant.note",
        Lane = lane,
        Destination = new Destination { Mailbox = mailbox },
        Payload = new AssistantNote { Text = text }.ToByteString(),
    };

    public Task<SendReply> SendAsync(Body body, string scope = "scope-a", string? key = null) =>
        Service.SendAsync(new SendRequest(scope, body.Kind, body, key));

    public async Task<OutboxEntry> EntryAsync(SendReply reply, string scope = "scope-a") =>
        (await new OutboxStore(OutboxBucket).GetAsync(scope, Convert.ToHexStringLower(reply.EnvelopeId)))!;

    public Body SealedBody(int index = 0) => Body.Parser.ParseFrom(Crypto.Sealed[index].Body);
}
