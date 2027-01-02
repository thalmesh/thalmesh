namespace Thalmesh.Agent.Tests.Receive;

/// <summary>The gap wait counts only while the agent is awake and hears its hubs: after a pause it starts anew.</summary>
public sealed class GapWaitLinkTests
{
    private static async Task<ReceiveHarness> HeldBehindAGapAsync()
    {
        var h = new ReceiveHarness();
        h.Receiver.TracksLink = true;
        await h.FromBAsync(); // seq 1 never arrives
        var (second, _) = await h.FromBAsync();
        await h.Receiver.HeardAsync("scope-a");
        await h.HandleAsync(second);
        return h;
    }

    // A hub answers with nothing more to give.
    private static async Task AnsweredAsync(ReceiveHarness h)
    {
        await h.Receiver.HeardAsync("scope-a");
        await h.Receiver.HeardAsync("scope-a", drained: true);
    }

    // One tick a step, hearing the hub before each.
    private static async Task LinkedAsync(ReceiveHarness h, TimeSpan total)
    {
        var step = TimeSpan.FromSeconds(10);
        for (var waited = TimeSpan.Zero; waited < total; waited += step)
        {
            h.Clock.Advance(step);
            await AnsweredAsync(h);
            await h.Receiver.TickAsync();
        }
    }

    [Fact]
    public async Task The_wait_does_not_run_out_during_a_sleep()
    {
        var h = await HeldBehindAGapAsync();

        await h.TickAsync(TimeSpan.FromMinutes(5)); // awake again, no hub heard yet
        await AnsweredAsync(h);
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(h.Delivery.Delivered);
        Assert.Equal(0, h.Receiver.Counters.Skipped);
    }

    [Fact]
    public async Task The_wait_starts_anew_after_a_lost_link()
    {
        var h = await HeldBehindAGapAsync();
        await LinkedAsync(h, TimeSpan.FromSeconds(50));
        await h.TickAsync(TimeSpan.FromMinutes(5));

        await LinkedAsync(h, TimeSpan.FromSeconds(50));
        Assert.Empty(h.Delivery.Delivered);

        await LinkedAsync(h, TimeSpan.FromSeconds(20));
        Assert.Equal([2UL], h.Delivery.Seqs);
        Assert.Equal(1, h.Receiver.Counters.Skipped);
    }

    [Fact]
    public async Task A_restart_starts_the_wait_anew()
    {
        var h = await HeldBehindAGapAsync();
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Restart();
        h.Receiver.TracksLink = true;

        await h.Receiver.HeardAsync("scope-a");
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(h.Delivery.Delivered);
    }

    [Fact]
    public async Task A_link_lost_late_in_the_wait_does_not_end_it()
    {
        var h = await HeldBehindAGapAsync();
        await LinkedAsync(h, TimeSpan.FromSeconds(40));

        await h.TickAsync(TimeSpan.FromSeconds(25)); // past the 60 s, no hub since 25 s

        Assert.Equal(0, h.Receiver.Counters.Skipped);
    }

    [Fact]
    public async Task A_restart_with_two_held_messages_gives_nothing_up()
    {
        var h = await HeldBehindAGapAsync();
        h.Clock.Advance(TimeSpan.FromHours(1));
        await AnsweredAsync(h);
        var (third, _) = await h.FromBAsync();
        await h.HandleAsync(third);
        h.Restart();
        h.Receiver.TracksLink = true;

        await h.Receiver.HeardAsync("scope-a");
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(0, h.Receiver.Counters.Skipped);
        Assert.Empty(h.Delivery.Delivered);
    }
}
