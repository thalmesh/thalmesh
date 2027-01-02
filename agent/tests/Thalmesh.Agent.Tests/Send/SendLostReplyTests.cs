using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Send;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Agent.Tests.Outbox;

namespace Thalmesh.Agent.Tests.Send;

/// <summary>The store files an entry and its reply is lost: the repeat of the request must not file a second one.</summary>
public sealed class SendLostReplyTests
{
    [Fact]
    public async Task A_repeat_after_a_lost_store_reply_gets_the_filed_message()
    {
        var h = new SendHarness();
        var bucket = new FlakyBucket { LoseCreateReplies = 1 };
        var outbox = new OutboxSender(new OutboxStore(bucket), new FakePublisher(), h.Clock);
        var service = new SendService(h.Factory, outbox, new IdempotencyStore(h.IdemBucket));
        var request = new SendRequest("scope-a", SendHarness.Note().Kind, SendHarness.Note(), "client-1");
        await Assert.ThrowsAsync<IOException>(() => service.SendAsync(request));

        var again = await service.SendAsync(request);

        var (filed, _) = await new OutboxStore(bucket).LoadAllAsync();
        var entry = Assert.Single(filed);
        Assert.Equal(entry.Id, Convert.ToHexStringLower(again.EnvelopeId));
    }

    [Fact]
    public async Task A_repeat_after_the_filed_message_was_already_acked_sends_nothing_new()
    {
        var h = new SendHarness();
        var bucket = new FlakyBucket { LoseCreateReplies = 1 };
        var publisher = new FakePublisher();
        var idempotency = new IdempotencyStore(h.IdemBucket);
        var outbox = new OutboxSender(new OutboxStore(bucket), publisher, h.Clock, idempotency: idempotency);
        var service = new SendService(h.Factory, outbox, idempotency);
        var request = new SendRequest("scope-a", SendHarness.Note().Kind, SendHarness.Note(), "client-1");
        await Assert.ThrowsAsync<IOException>(() => service.SendAsync(request));
        await outbox.PassAsync();
        var filed = Assert.Single(publisher.Calls).MsgId;
        Assert.Equal(1, await outbox.AckAsync("scope-a", "node-b", [filed]));

        var again = await service.SendAsync(request);

        Assert.Equal(filed, Convert.ToHexStringLower(again.EnvelopeId));
        Assert.Empty(await outbox.EntriesAsync());
    }
}
