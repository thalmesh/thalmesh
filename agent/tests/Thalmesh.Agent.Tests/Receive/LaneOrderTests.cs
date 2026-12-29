using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>Rule 9 (per-lane order, gap wait, floor) and the first version's backlog tests: each delivered once, in order.</summary>
public sealed class LaneOrderTests
{
    [Fact]
    public async Task OutOfOrder_IsDeliveredInSeqOrder()
    {
        var h = new ReceiveHarness();
        var e = await ThreeAsync(h);
        await h.HandleAsync(e[0]);
        await h.HandleAsync(e[2]);
        Assert.Equal([1UL], h.Delivery.Seqs);
        await h.HandleAsync(e[1]);
        Assert.Equal([1UL, 2UL, 3UL], h.Delivery.Seqs);
    }

    [Fact]
    public async Task Gap_IsSkippedAfterSixtySecondsAndALateSeqIsDroppedUnacked()
    {
        var h = new ReceiveHarness();
        var e = await ThreeAsync(h);
        await h.HandleAsync(e[0]);
        await h.HandleAsync(e[2]);
        await h.TickAsync(TimeSpan.FromSeconds(59));
        Assert.Equal([1UL], h.Delivery.Seqs);
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([1UL, 3UL], h.Delivery.Seqs);
        Assert.Equal(1, h.Receiver.Counters.Skipped);
        var lane = await new LaneStore(h.LanesBucket).GetAsync("scope-a.node-b.main");
        Assert.Equal((3UL, "2-2"), (lane.Floor, lane.Skips.Single()));

        await h.TickAsync(TimeSpan.FromSeconds(5));
        var acked = h.AcksToB().SelectMany(a => a).Count();
        Assert.Equal(ReceiveOutcome.Dropped, await h.HandleAsync(e[1]));
        await h.TickAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(acked, h.AcksToB().SelectMany(a => a).Count());
        Assert.Equal(1, h.Receiver.Counters.Dropped["below floor"]);
    }

    [Fact]
    public async Task WaitingEnvelopes_SurviveARestart()
    {
        var h = new ReceiveHarness();
        var e = await ThreeAsync(h);
        await h.HandleAsync(e[0]);
        await h.HandleAsync(e[2]);
        h.Restart();
        await h.HandleAsync(e[1]);
        Assert.Equal([1UL, 2UL, 3UL], h.Delivery.Seqs);
    }

    [Fact]
    public async Task Backlog_AfterAStop_EachDeliveredOnceInOrder()
    {
        var h = new ReceiveHarness();
        var e = await ThreeAsync(h);
        var more = await ThreeAsync(h);
        await h.HandleAsync(e[0]);
        await h.HandleAsync(e[1]);
        h.Restart();
        h.Clock.Advance(TimeSpan.FromHours(2));
        foreach (var bytes in new[] { more[1], e[1], e[2], more[0], e[2], more[2] })
        {
            await h.HandleAsync(bytes);
        }

        Assert.Equal([1UL, 2UL, 3UL, 4UL, 5UL, 6UL], h.Delivery.Seqs);
        Assert.Equal(6UL, (await new LaneStore(h.LanesBucket).GetAsync("scope-a.node-b.main")).Floor);
    }

    [Fact]
    public async Task Lanes_AreIndependent()
    {
        var h = new ReceiveHarness();
        await h.FromBAsync("a");
        var a2 = (await h.FromBAsync("a")).Bytes;
        var b1 = (await h.FromBAsync("b")).Bytes;
        await h.HandleAsync(a2);
        await h.HandleAsync(b1);
        Assert.Equal(["b"], h.Delivery.Delivered.Select(d => d.Lane));
    }

    [Fact]
    public async Task LocalInDown_DeliveryIsRetriedOnTheTick()
    {
        var h = new ReceiveHarness();
        var e = await ThreeAsync(h);
        h.Delivery.Down = true;
        await h.HandleAsync(e[0]);
        Assert.Empty(h.Delivery.Delivered);
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([1UL], h.Delivery.Seqs);
        h.Restart();
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([1UL], h.Delivery.Seqs);
    }

    private static async Task<byte[][]> ThreeAsync(ReceiveHarness h) =>
        [(await h.FromBAsync()).Bytes, (await h.FromBAsync()).Bytes, (await h.FromBAsync()).Bytes];
}
