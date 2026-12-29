using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>The first version's retry tests and the transport parts of its consumer tests, without its park.</summary>
public sealed class RetryTests
{
    [Fact]
    public async Task FinalError_DropsTheEntryAndTheLaneGoesOnInTheSamePass()
    {
        var h = new OutboxHarness();
        var bad = await h.AddAsync();
        var good = await h.AddAsync();
        h.Publisher.Final.Add(bad.Id);

        await h.PassAsync();
        Assert.Null(await h.GetAsync(bad.Id));
        Assert.Equal(1, h.Publisher.StoredOf(good.Id));
        Assert.Equal(1, (await h.Sender.StatusAsync()).Counters.Dropped);
        Assert.Equal([DeliveryPhase.Dropped], h.Events.PhasesOf(bad.Id));
    }

    // Regression for the review finding: a first send that keeps failing must hold its lane for as long as it is
    // tried, so no later seq reaches the receiver, whose gap skip would then lose it for good.
    [Fact]
    public async Task FailingFirstSend_HoldsItsLaneUntilStored()
    {
        var h = new OutboxHarness();
        var n1 = await h.AddAsync();
        var n2 = await h.AddAsync();
        h.Publisher.AlwaysFail.Add(n1.Id);

        await h.StepAsync(TimeSpan.FromMinutes(5), 12 * 6);
        Assert.True(h.Publisher.CallsOf(n1.Id) > 60);
        Assert.Equal(0, h.Publisher.CallsOf(n2.Id));
        Assert.Contains(n1.Key, (await h.Sender.StatusAsync()).Retrying);

        h.Publisher.AlwaysFail.Clear();
        await h.StepAsync(TimeSpan.FromMinutes(5));
        Assert.Equal([n1.Id, n2.Id], h.Publisher.Stored);
        Assert.Empty((await h.Sender.StatusAsync()).Retrying);
    }

    [Fact]
    public async Task FailingFirstSend_IsTriedAgainAtOnceAfterARestart()
    {
        var h = new OutboxHarness();
        var n1 = await h.AddAsync();
        h.Publisher.AlwaysFail.Add(n1.Id);
        await h.StepAsync(TimeSpan.FromSeconds(1), 30);
        var calls = h.Publisher.CallsOf(n1.Id);

        h.Publisher.AlwaysFail.Clear();
        h.Restart();
        await h.PassAsync();
        Assert.Equal(calls + 1, h.Publisher.CallsOf(n1.Id));
        Assert.Equal(1, h.Publisher.StoredOf(n1.Id));
    }

    [Fact]
    public async Task OrderKeptAcrossAFailure_OtherLanesGoOn()
    {
        var h = new OutboxHarness();
        var nova1 = await h.AddAsync("nova");
        var nova2 = await h.AddAsync("nova");
        var vega = await h.AddAsync("vega");
        h.Publisher.FailNext = 1;

        await h.PassAsync();
        Assert.Equal([vega.Id], h.Publisher.Stored);

        h.Advance(h.Options.Backoff(1));
        await h.PassAsync();
        Assert.Equal([vega.Id, nova1.Id, nova2.Id], h.Publisher.Stored);
        Assert.Equal(2, h.Publisher.CallsOf(nova1.Id));
    }

    [Fact]
    public async Task WithinALane_SeqDecidesTheOrderNotTheEnqueueTime()
    {
        var h = new OutboxHarness();
        var late = await h.AddAsync(tweak: x => x with { Seq = 2 });
        h.Advance(TimeSpan.FromSeconds(1));
        var early = await h.AddAsync(tweak: x => x with { Seq = 1, Id = "e00" });

        await h.PassAsync();
        Assert.Equal([early.Id, late.Id], h.Publisher.Stored);
    }

    [Fact]
    public void Backoff_DoublesFromTwoSecondsUpToFiveMinutes()
    {
        var o = new OutboxOptions();
        Assert.Equal(TimeSpan.FromSeconds(2), o.Backoff(1));
        Assert.Equal(TimeSpan.FromSeconds(4), o.Backoff(2));
        Assert.Equal(TimeSpan.FromSeconds(256), o.Backoff(8));
        Assert.Equal(TimeSpan.FromMinutes(5), o.Backoff(9));
        Assert.Equal(TimeSpan.FromMinutes(5), o.Backoff(30));
    }
}
