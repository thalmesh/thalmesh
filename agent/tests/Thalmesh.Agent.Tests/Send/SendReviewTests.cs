using Google.Protobuf;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Send;
using Thalmesh.Messaging.App.V1;

namespace Thalmesh.Agent.Tests.Send;

/// <summary>Idempotency across crashes, lane kinds, expiry and size checks before a seq is used, scope stamping.</summary>
public sealed class SendReviewTests
{
    [Fact]
    public async Task IdemWriteFails_TheEntryIsTakenBackAndTheReplySaysSendAgain()
    {
        var h = new SendHarness();
        h.IdemBucket.FailWrites = new IOException("disk");
        var reply = await h.SendAsync(SendHarness.Note(), key: "host-1-9");

        Assert.Equal(SendState.Rejected, reply.State);
        Assert.Equal(0, h.OutboxBucket.Count);

        h.IdemBucket.FailWrites = null;
        Assert.Equal(SendState.Queued, (await h.SendAsync(SendHarness.Note(), key: "host-1-9")).State);
        Assert.Equal(1, h.OutboxBucket.Count);
    }

    [Fact]
    public async Task CrashBetweenOutboxAndIdem_IsRepairedAtStartAndTheRepeatSendsNothing()
    {
        var h = new SendHarness();
        var first = await h.SendAsync(SendHarness.Note(), key: "host-1-10");
        await h.IdemBucket.DeleteAsync(IdempotencyStore.Key("scope-a", IdempotencyStore.Hash("host-1-10")));

        var restarted = new SendService(h.Factory, h.Outbox, new IdempotencyStore(h.IdemBucket));
        var again = await restarted.SendAsync(new SendRequest("scope-a", "assistant.note", SendHarness.Note(), "host-1-10"));

        Assert.Equal(first.EnvelopeId, again.EnvelopeId);
        Assert.Equal(1, h.OutboxBucket.Count);
    }

    [Fact]
    public async Task LaneKind_AnOrderedLaneRefusesUnorderedAndTheReverse()
    {
        var h = new SendHarness();
        await h.SendAsync(SendHarness.Note(lane: "chat"));
        var unordered = SendHarness.Note(lane: "chat");
        unordered.Unordered = true;
        Assert.Equal("lane is ordered", (await h.SendAsync(unordered)).Reason);

        var presence = SendHarness.Note(lane: "presence");
        presence.Unordered = true;
        await h.SendAsync(presence);
        Assert.Equal("lane is unordered", (await h.SendAsync(SendHarness.Note(lane: "presence"))).Reason);
        Assert.Equal(2, h.OutboxBucket.Count);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(-60_000L)]
    [InlineData(0L)]
    public async Task Expiry_InThePastOrNegativeIsRefused(long offsetMs)
    {
        var h = new SendHarness();
        var body = SendHarness.Note();
        body.ExpiresAtUnixMs = offsetMs == -1 ? -5 : h.Now + offsetMs;
        Assert.Equal("bad expiry", (await h.SendAsync(body)).Reason);
        Assert.Equal(0, h.SeqBucket.Count);
    }

    [Fact]
    public async Task TooLarge_IsRefusedBeforeASeqIsReserved()
    {
        var h = new SendHarness();
        var body = SendHarness.Note(new string('x', EnvelopeFactory.MaxBodyBytes));
        Assert.Equal("too large", (await h.SendAsync(body)).Reason);
        Assert.Equal(0, h.SeqBucket.Count);
        Assert.Empty(h.Crypto.Sealed);
    }

    [Fact]
    public async Task Stamping_OverwritesScopeAndNodeSetByTheClient()
    {
        var h = new SendHarness();
        var body = SendHarness.Note();
        body.Scope = "work";
        body.Node = "node-c";
        body.SentAtUnixMs = 1;
        await h.SendAsync(body);

        var sealedBody = h.SealedBody();
        Assert.Equal(("scope-a", "node-a", h.Now), (sealedBody.Scope, sealedBody.Node, sealedBody.SentAtUnixMs));
        Assert.Equal("scope-a", h.Crypto.Sealed[0].Scope);
        Assert.Equal("scope-a", h.Crypto.Sealed[0].Recipients.Single().Scope);
    }

    [Fact]
    public async Task AMailboxAndRoleInBothScopes_ResolveInTheSubjectsScope()
    {
        var h = new SendHarness();
        h.Work.With("node-w", SendHarness.MailboxB).Holding("assistant", "node-w");
        h.Roster.Holding("assistant", "node-b");

        var work = await h.EntryAsync(await h.SendAsync(SendHarness.Note(), "work"), "work");
        Assert.Equal(("work.node.mbx0000000000b.in", "node-w"), (work.Subject, work.AddressedTo));
        Assert.Equal(("work", "node-w"), (h.Crypto.Sealed[0].Recipients.Single().Scope, h.Crypto.Sealed[0].Recipients.Single().NodeId));

        var role = SendHarness.Note();
        role.Destination = new Thalmesh.Messaging.V1.Destination { Role = "assistant" };
        await h.SendAsync(role, "scope-a");
        Assert.Equal(("scope-a", "node-b"), (h.Crypto.Sealed[1].Recipients.Single().Scope, h.Crypto.Sealed[1].Recipients.Single().NodeId));
    }
}
