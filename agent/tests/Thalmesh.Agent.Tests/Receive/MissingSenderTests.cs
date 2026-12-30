using Thalmesh.Agent.Receive;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>
/// A sender can be missing from the verified roster without being revoked: two records conflict, or its admin was
/// revoked and no other has signed it again. A Body filed and acked before waits for it (contracts 2.5).
/// </summary>
public sealed class MissingSenderTests
{
    private const string Mailbox = "mbx0000000000b";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ABodyWaitsWhileItsSenderIsMissing_AndIsDeliveredWhenItIsBack(bool unordered, bool restart)
    {
        var h = await WithWaitingAsync(2, unordered);
        for (var i = 0; i < 3; i++)
        {
            await h.TickAsync(TimeSpan.FromMinutes(1));
        }

        Assert.Empty(h.Delivery.Delivered);
        Assert.Empty(h.Receiver.Counters.Dropped);
        if (restart)
        {
            h.Restart();
            await h.TickAsync(TimeSpan.FromSeconds(1));
            Assert.Empty(h.Delivery.Delivered);
        }

        h.Roster.With("node-b", Mailbox);
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, h.Delivery.Delivered.Count);
        if (!unordered)
        {
            Assert.Equal([1UL, 2UL], h.Delivery.Seqs);
        }
    }

    [Fact]
    public async Task ABodyThatExpiresMeanwhile_IsDroppedAndTheLaneGoesOn()
    {
        var h = new ReceiveHarness();
        var first = (await h.FromBAsync(tweak: b => b.ExpiresAtUnixMs = b.SentAtUnixMs + 60_000)).Bytes;
        var second = (await h.FromBAsync()).Bytes;
        h.Delivery.Down = true;
        await h.HandleAsync(first);
        await h.HandleAsync(second);
        h.Roster.Without("node-b");
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromMinutes(4));
        Assert.Equal(1, h.Receiver.Counters.Dropped["expired before delivery"]);
        Assert.Empty(h.Delivery.Delivered);

        h.Roster.With("node-b", Mailbox);
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([2UL], h.Delivery.Seqs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyWhoseMissingSenderIsRevokedLater_IsDroppedWithinAMinute(bool unordered)
    {
        var h = await WithWaitingAsync(1, unordered);
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Empty(h.Receiver.Counters.Dropped);

        h.Roster.Revoked("node-b");
        await h.TickAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, h.Receiver.Counters.Dropped["sender revoked before delivery"]);
        Assert.Empty(h.Delivery.Delivered);
    }

    [Fact]
    public async Task ABodyWhoseMissingSenderComesBackWithAnotherKey_IsDropped()
    {
        var h = await WithWaitingAsync(1, unordered: false);
        await h.TickAsync(TimeSpan.FromSeconds(1));
        h.Roster.With("node-b", Mailbox).ReEnrolled("node-b", new string('0', 32));
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1, h.Receiver.Counters.Dropped["sender's key replaced before delivery"]);
        Assert.Empty(h.Delivery.Delivered);
    }

    [Fact]
    public async Task ARecordFiledWithoutAKey_IsDroppedWhileItsSenderIsMissing()
    {
        var h = new ReceiveHarness();
        var (bytes, body) = await h.FromBAsync();
        h.Delivery.Down = true;
        await h.HandleAsync(bytes);
        await SignerKeyTests.DropFieldAsync(h.InboxBucket, InboxStore.Key("scope-a", "node-b", ReceiveHarness.Hex(body)), "signer_key_id");
        h.Restart();
        h.Roster.Without("node-b");
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1, h.Receiver.Counters.Dropped["sender revoked before delivery"]);
    }

    // count Bodies of node-b filed while LOCAL_IN was down; then node-b leaves the roster and LOCAL_IN is back.
    private static async Task<ReceiveHarness> WithWaitingAsync(int count, bool unordered)
    {
        var h = new ReceiveHarness();
        h.Delivery.Down = true;
        for (var i = 0; i < count; i++)
        {
            await h.HandleAsync((await h.FromBAsync(unordered: unordered)).Bytes);
        }

        h.Roster.Without("node-b");
        h.Delivery.Down = false;
        return h;
    }
}
