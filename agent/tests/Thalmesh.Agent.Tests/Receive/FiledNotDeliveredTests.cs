using Thalmesh.Agent.Receive;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>A filed Body reaches LOCAL_IN while the agent runs, also when filing or delivering it failed halfway.</summary>
public sealed class FiledNotDeliveredTests
{
    [Fact]
    public async Task UnorderedMail_WhoseDeliveryThrew_IsDeliveredWithoutARestart()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(unordered: true);
        h.Delivery.Throw = new IOException("connection lost");
        await Assert.ThrowsAsync<IOException>(() => h.HandleAsync(bytes));
        h.Delivery.Throw = null;

        await h.HandleAsync(bytes); // the hub delivers it again
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Single(h.Delivery.Delivered);
    }

    [Fact]
    public async Task UnorderedMail_WhoseFilingAnswerWasLost_IsDelivered()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(unordered: true);
        h.Inbox.LoseNextCreateReply = true;
        await Assert.ThrowsAsync<TimeoutException>(() => h.HandleAsync(bytes));

        Assert.Equal(ReceiveOutcome.Duplicate, await h.HandleAsync(bytes));
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Single(h.Delivery.Delivered);
    }

    [Fact]
    public async Task OrderedMail_WhoseFilingAnswerWasLost_KeepsItsPlaceInTheLane()
    {
        var h = new ReceiveHarness();
        var (first, _) = await h.FromBAsync();
        var (second, _) = await h.FromBAsync();
        h.Inbox.LoseNextCreateReply = true;
        await Assert.ThrowsAsync<TimeoutException>(() => h.HandleAsync(first));

        await h.HandleAsync(second);
        await h.HandleAsync(first);
        await h.TickAsync(TimeSpan.FromSeconds(61)); // past the gap wait

        Assert.Equal([1UL, 2UL], h.Delivery.Seqs);
        Assert.Equal(0, h.Receiver.Counters.Skipped);
    }
}
