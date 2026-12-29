using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>The first version's bus tests, with the resend backoff of the contracts (3.4).</summary>
public sealed class BusTests
{
    [Fact]
    public async Task OrderAndRetry_HoldsTheLaneAndRetriesWithTheSameMsgId()
    {
        var h = new OutboxHarness();
        var first = await h.AddAsync();
        var second = await h.AddAsync();
        h.Publisher.FailNext = 1;

        await h.PassAsync();
        Assert.Empty(h.Publisher.Stored);
        Assert.Equal(0, h.Publisher.CallsOf(second.Id));

        h.Advance(h.Options.Backoff(1));
        await h.PassAsync();
        Assert.Equal([first.Id, second.Id], h.Publisher.Stored);
        Assert.Equal(2, h.Publisher.CallsOf(first.Id));
        Assert.Equal(2u, (await h.GetAsync(first.Id))!.Attempts);
        Assert.True((await h.GetAsync(second.Id))!.Sent);
    }

    [Fact]
    public async Task ResendUnacked_AfterTenMinutesUntilAcked()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();

        await h.StepAsync(TimeSpan.FromMinutes(9));
        Assert.Equal(1, h.Publisher.StoredOf(e.Id));
        await h.StepAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(2, h.Publisher.StoredOf(e.Id));

        Assert.Equal(1, await h.Sender.AckAsync("scope-a", "node-b", [e.Id]));
        await h.StepAsync(TimeSpan.FromHours(7));
        Assert.Equal(2, h.Publisher.StoredOf(e.Id));
        Assert.Null(await h.GetAsync(e.Id));
        Assert.Equal([DeliveryPhase.Published, DeliveryPhase.Acked], h.Events.PhasesOf(e.Id));
    }

    [Fact]
    public async Task ResendInterval_DoublesFromTenMinutesUpToSixHours()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        var expected = new[] { 10, 20, 40, 80, 160, 320, 360, 360 };
        for (var i = 0; i < expected.Length; i++)
        {
            await h.StepAsync(TimeSpan.FromMinutes(expected[i]) - TimeSpan.FromSeconds(1));
            Assert.Equal(i + 1, h.Publisher.StoredOf(e.Id));
            await h.StepAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(i + 2, h.Publisher.StoredOf(e.Id));
        }
    }

    [Fact]
    public async Task Unacked_IsResentUntilItsDeadlineAndNeverParked()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        await h.StepAsync(TimeSpan.FromMinutes(30), (2 * 24 * 7) + 1);

        Assert.InRange(h.Publisher.StoredOf(e.Id), 30, 40);
        Assert.Null(await h.GetAsync(e.Id));
        Assert.Equal(DeliveryPhase.Expired, h.Events.PhasesOf(e.Id)[^1]);
    }

    [Fact]
    public async Task Once_IsNotResentAndExpiresAtItsDeadline()
    {
        var h = new OutboxHarness();
        var once = await h.AddAsync("ask", x => x with { Once = true, DeadlineMs = x.EnqueuedAtMs + 600_000 });
        await h.PassAsync();
        await h.StepAsync(TimeSpan.FromMinutes(9));
        Assert.Equal(1, h.Publisher.StoredOf(once.Id));
        Assert.NotNull(await h.GetAsync(once.Id));

        await h.StepAsync(TimeSpan.FromMinutes(2));
        Assert.Equal(1, h.Publisher.StoredOf(once.Id));
        Assert.Null(await h.GetAsync(once.Id));
    }

    [Fact]
    public async Task Once_IsRetriedUntilStoredWhileItsLaneWaits()
    {
        var h = new OutboxHarness();
        var once = await h.AddAsync("ask", x => x with { Once = true, DeadlineMs = x.EnqueuedAtMs + 600_000 });
        var after = await h.AddAsync("ask");
        h.Publisher.FailNext = 3;
        await h.StepAsync(TimeSpan.FromSeconds(30), 4);

        Assert.Equal(4, h.Publisher.CallsOf(once.Id));
        Assert.Equal([once.Id, after.Id], h.Publisher.Stored);
    }
}
