namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>A clock set back must not silence the outbox for as long as it was set back.</summary>
public sealed class ClockSetBackTests
{
    private static readonly TimeSpan Back = TimeSpan.FromHours(1);

    [Fact]
    public async Task A_failed_send_is_tried_again_after_the_clock_went_back()
    {
        var h = new OutboxHarness();
        var entry = await h.AddAsync();
        h.Publisher.FailNext = 1;
        await h.PassAsync();

        h.Clock.AdjustTime(h.Clock.GetUtcNow() - Back);
        await h.PassAsync();

        Assert.Equal([entry.Id], h.Publisher.Stored);
    }

    [Fact]
    public async Task An_unacked_entry_is_resent_after_the_clock_went_back()
    {
        var h = new OutboxHarness();
        var entry = await h.AddAsync();
        await h.PassAsync();

        h.Clock.AdjustTime(h.Clock.GetUtcNow() - Back);
        await h.PassAsync();
        await h.StepAsync(h.Options.ResendAfter / 2);

        Assert.Equal(2, h.Publisher.CallsOf(entry.Id));
    }

    [Fact]
    public async Task Paced_resends_go_on_after_the_clock_went_back()
    {
        var h = new OutboxHarness();
        await h.AddAsync("one");
        var second = await h.AddAsync("two");
        await h.PassAsync();
        h.Sender.Reconnected();
        await h.PassAsync();

        h.Clock.AdjustTime(h.Clock.GetUtcNow() - Back);
        await h.PassAsync();

        Assert.Equal(2, h.Publisher.CallsOf(second.Id));
    }
}
