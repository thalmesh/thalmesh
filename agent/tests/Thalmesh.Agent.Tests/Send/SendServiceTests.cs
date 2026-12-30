using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Send;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Send;

/// <summary>Local send requests (contracts 2.2, 5.1): stamping, seq per lane, OUTBOX filing, idempotency.</summary>
public sealed class SendServiceTests
{
    [Fact]
    public async Task Send_StampsSealsAndFilesBeforeItReplies()
    {
        var h = new SendHarness();
        var reply = await h.SendAsync(SendHarness.Note());

        Assert.Equal(SendState.Queued, reply.State);
        Assert.Equal(16, reply.EnvelopeId.Length);
        Assert.Equal(1UL, reply.Seq);
        var body = h.SealedBody();
        Assert.Equal(("node-a", "scope-a", 1UL, h.Now), (body.Node, body.Scope, body.Seq, body.SentAtUnixMs));
        Assert.Equal(reply.EnvelopeId, body.EnvelopeId.ToByteArray());
        var entry = await h.EntryAsync(reply);
        Assert.Equal(("scope-a.node.mbx0000000000b.in", "node-b", "main"), (entry.Subject, entry.AddressedTo, entry.Lane));
        Assert.Equal(h.Now + TimeSpan.FromDays(7).TotalMilliseconds, entry.DeadlineMs);
        Assert.Equal(FakeKeyId("scope-a", "node-b"), h.Crypto.Sealed[0].Recipients.Single().KeyId);
    }

    [Fact]
    public async Task Seq_IsPerLaneAndUnorderedLanesCarryZero()
    {
        var h = new SendHarness();
        Assert.Equal(1UL, (await h.SendAsync(SendHarness.Note(lane: "main"))).Seq);
        Assert.Equal(2UL, (await h.SendAsync(SendHarness.Note(lane: "main"))).Seq);
        Assert.Equal(1UL, (await h.SendAsync(SendHarness.Note(lane: "other"))).Seq);
        var presence = SendHarness.Note(lane: "presence");
        presence.Unordered = true;
        Assert.Equal(0UL, (await h.SendAsync(presence)).Seq);
        Assert.Equal("u"u8.ToArray(), (await h.SeqBucket.GetAsync("scope-a.presence"))!.Value);
    }

    [Fact]
    public async Task Once_ExpiresWithinTenMinutesAndTheHeaderRoundsUp()
    {
        var h = new SendHarness();
        var body = SendHarness.Note();
        body.Once = true;
        var reply = await h.SendAsync(body);

        var expires = h.Now + 600_000;
        Assert.Equal(expires, h.SealedBody().ExpiresAtUnixMs);
        Assert.Equal(((expires / 60_000) + 1) * 60_000, h.Crypto.Sealed[0].Header.ExpiresAtUnixMs);
        var entry = await h.EntryAsync(reply);
        Assert.True(entry.Once);
        Assert.Equal(expires, entry.DeadlineMs);
    }

    [Fact]
    public async Task Role_IsSealedToItsHolderAndAckedOnlyByIt_AlsoAfterTheRoleMoved()
    {
        var h = new SendHarness();
        h.Roster.Holding("assistant", "node-b");
        var body = SendHarness.Note();
        body.Destination = new Destination { Role = "assistant" };
        var entry = await h.EntryAsync(await h.SendAsync(body));

        Assert.Equal(("scope-a.role.assistant.in", "node-b"), (entry.Subject, entry.AddressedTo));
        Assert.Equal("node-b", h.Crypto.Sealed[0].Recipients.Single().NodeId);
        h.Roster.Holding("assistant", "node-a");
        Assert.Equal(0, await h.Outbox.AckAsync("scope-a", "node-a", [entry.Id]));
        Assert.Equal(1, await h.Outbox.AckAsync("scope-a", "node-b", [entry.Id]));
    }

    [Fact]
    public async Task IdempotencyKey_ARepeatGetsTheFirstAnswerAndFilesNothing()
    {
        var h = new SendHarness();
        var first = await h.SendAsync(SendHarness.Note(), key: "host-1-7");
        var again = await h.SendAsync(SendHarness.Note("changed"), key: "host-1-7");
        var other = await h.SendAsync(SendHarness.Note(), key: "host-1-8");

        Assert.Equal(first.EnvelopeId, again.EnvelopeId);
        Assert.Equal(first.Seq, again.Seq);
        Assert.NotEqual(first.EnvelopeId, other.EnvelopeId);
        Assert.Equal(2, h.OutboxBucket.Count);
        Assert.Equal(2, h.Crypto.Sealed.Count);
    }

    [Fact]
    public async Task IdempotencyKey_IsPerScope()
    {
        var h = new SendHarness();
        await h.SendAsync(SendHarness.Note(), key: "k");
        var work = await h.SendAsync(SendHarness.Note(mailbox: "mbx00000000wkc"), "work", "k");
        Assert.Equal(SendState.Queued, work.State);
        Assert.Equal(2, h.OutboxBucket.Count);
    }

    internal static byte[] FakeKeyId(string scope, string node) => Fakes.FakeRoster.KeyIdOf(scope, node);
}
