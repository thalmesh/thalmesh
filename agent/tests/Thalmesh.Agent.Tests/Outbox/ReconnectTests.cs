namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>The first version's reconnect tests and the portable parts of its rate limit tests.</summary>
public sealed class ReconnectTests
{
    [Fact]
    public async Task Reconnect_SendsWhatTheOutageHeldAndResendsTheUnackedOnce()
    {
        var h = new OutboxHarness();
        var bus = await h.AddAsync("bus");
        await h.PassAsync();
        var dm1 = await h.AddAsync("dm");
        var dm2 = await h.AddAsync("dm");
        h.Publisher.FailNext = 1;
        for (var i = 0; i < 3; i++)
        {
            await h.PassAsync();
        }

        Assert.Equal(0, h.Publisher.StoredOf(dm1.Id));
        Assert.Equal(0, h.Publisher.StoredOf(dm2.Id));

        h.Sender.Reconnected();
        await h.PassAsync();
        Assert.Equal(2, h.Publisher.StoredOf(bus.Id));
        Assert.Equal([dm1.Id, dm2.Id], h.Publisher.Stored.Where(s => s != bus.Id));
    }

    // Unlinked hubs: after a reconnect the hub reached may never have stored an entry, so every unacked entry is
    // replayed, also those already resent.
    [Fact]
    public async Task Reconnect_KicksEveryUnackedEntryAlsoAfterResends()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        await h.StepAsync(h.Options.ResendAfter);
        Assert.Equal(2, h.Publisher.StoredOf(e.Id));

        h.Sender.Reconnected();
        await h.PassAsync();
        Assert.Equal(3, h.Publisher.StoredOf(e.Id));

        h.Restart();
        h.Sender.Reconnected();
        await h.StepAsync(h.Options.KickEvery);
        Assert.Equal(4, h.Publisher.StoredOf(e.Id));
    }

    [Fact]
    public async Task Restart_KeepsTheResendCountAndItsInterval()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        await h.StepAsync(TimeSpan.FromMinutes(10));
        await h.StepAsync(TimeSpan.FromMinutes(20));
        Assert.Equal(3, h.Publisher.StoredOf(e.Id));

        h.Restart();
        await h.PassAsync();
        Assert.Equal(2, (await h.GetAsync(e.Id))!.Resends);
        await h.StepAsync(TimeSpan.FromMinutes(39));
        Assert.Equal(3, h.Publisher.StoredOf(e.Id));
        await h.StepAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(4, h.Publisher.StoredOf(e.Id));
    }

    [Fact]
    public async Task Restart_SpreadsResendsThatFellDueWhileDown()
    {
        var h = new OutboxHarness();
        await h.AddAsync("a");
        await h.AddAsync("b");
        await h.AddAsync("c");
        await h.PassAsync();
        Assert.Equal(3, h.Publisher.Stored.Count);

        h.Advance(TimeSpan.FromMinutes(11));
        h.Restart();
        await h.PassAsync();
        Assert.Equal(4, h.Publisher.Stored.Count);
        await h.StepAsync(h.Options.KickEvery);
        Assert.Equal(5, h.Publisher.Stored.Count);
    }

    [Fact]
    public async Task Reconnect_ResendsAreSpreadInSeqOrder()
    {
        var h = new OutboxHarness();
        var ids = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add((await h.AddAsync()).Id);
        }

        await h.PassAsync();
        h.Sender.Reconnected();
        await h.PassAsync();
        Assert.Equal(5, h.Publisher.Stored.Count);
        for (var i = 0; i < 3; i++)
        {
            await h.StepAsync(h.Options.KickEvery);
            Assert.Equal(6 + i, h.Publisher.Stored.Count);
        }

        Assert.Equal(ids, h.Publisher.Stored.Skip(4));
    }

    [Fact]
    public async Task AReconnectOfOneScope_ReplaysOnlyThatScope()
    {
        var h = new OutboxHarness();
        var a = await h.AddAsync("a");
        var b = await h.AddAsync("b", x => x with { Scope = "scope-b", Subject = "scope-b.node.mbx0000000000b.in" });
        await h.PassAsync();

        h.Sender.Reconnected("scope-a");
        await h.PassAsync();
        await h.StepAsync(h.Options.KickEvery);
        Assert.Equal((2, 1), (h.Publisher.StoredOf(a.Id), h.Publisher.StoredOf(b.Id)));
    }

    [Fact]
    public async Task AReconnectOfOneScope_KeepsTheOtherScopesPublishBackoff()
    {
        var h = new OutboxHarness();
        var b = await h.AddAsync("b", x => x with { Scope = "scope-b", Subject = "scope-b.node.mbx0000000000b.in" });
        h.Publisher.AlwaysFail.Add(b.Id);
        await h.PassAsync();
        Assert.Equal(1, h.Publisher.CallsOf(b.Id));

        h.Sender.Reconnected("scope-a");
        await h.PassAsync();
        Assert.Equal(1, h.Publisher.CallsOf(b.Id));
        h.Sender.Reconnected("scope-b");
        await h.PassAsync();
        Assert.Equal(2, h.Publisher.CallsOf(b.Id));
    }

    // A wake clears every scope's publish backoff, not only one scope's: both publish in the next pass, long before
    // either backoff would have expired.
    [Fact]
    public async Task AWake_ClearsEveryScopesPublishBackoff()
    {
        var h = new OutboxHarness();
        var a = await h.AddAsync("a");
        var b = await h.AddAsync("b", x => x with { Scope = "scope-b", Subject = "scope-b.node.mbx0000000000b.in" });
        h.Publisher.AlwaysFail.Add(a.Id);
        h.Publisher.AlwaysFail.Add(b.Id);
        await h.PassAsync();
        await h.PassAsync();
        Assert.Equal((1, 1), (h.Publisher.CallsOf(a.Id), h.Publisher.CallsOf(b.Id)));

        h.Sender.Resumed();
        await h.PassAsync();
        Assert.Equal((2, 2), (h.Publisher.CallsOf(a.Id), h.Publisher.CallsOf(b.Id)));
    }

    // The link was down long enough for a long backoff. Back on the same hub, the held mail goes out in the next pass,
    // and what that hub already stored is not sent again.
    [Fact]
    public async Task Resumed_SendsWhatTheOutageHeldWithoutReplayingWhatIsStored()
    {
        var h = new OutboxHarness();
        var stored = await h.AddAsync("a");
        await h.PassAsync();
        var held = await h.AddAsync("b");
        h.Publisher.FailNext = 6;
        await h.StepAsync(TimeSpan.FromSeconds(33), 6);
        Assert.Equal(0, h.Publisher.StoredOf(held.Id));
        await h.PassAsync();
        Assert.Equal(0, h.Publisher.StoredOf(held.Id));

        h.Sender.Resumed("scope-b");
        await h.PassAsync();
        Assert.Equal(0, h.Publisher.StoredOf(held.Id));
        h.Sender.Resumed("scope-a");
        await h.PassAsync();
        Assert.Equal((1, 1), (h.Publisher.StoredOf(stored.Id), h.Publisher.StoredOf(held.Id)));
    }

    [Fact]
    public async Task Resumed_SpreadsResendsThatFellDueDuringTheSleep()
    {
        var h = new OutboxHarness();
        await h.AddAsync("a");
        await h.AddAsync("b");
        await h.PassAsync();

        h.Advance(TimeSpan.FromHours(8));
        h.Sender.Resumed();
        await h.PassAsync();
        Assert.Equal(3, h.Publisher.Stored.Count);
        await h.StepAsync(h.Options.KickEvery);
        Assert.Equal(4, h.Publisher.Stored.Count);
    }

    // A kicked entry waiting for its turn holds its lane: a newer seq must not reach a hub (possibly a new one)
    // before the replay, or the receiver would skip the replayed seq and then refuse it below its floor.
    [Fact]
    public async Task SpacedResend_HoldsANewerEnvelopeOfItsLane()
    {
        var h = new OutboxHarness();
        await h.AddAsync();
        var second = await h.AddAsync();
        await h.PassAsync();
        h.Sender.Reconnected();
        await h.PassAsync();
        var newer = await h.AddAsync();
        await h.PassAsync();
        Assert.Equal(1, h.Publisher.StoredOf(second.Id));
        Assert.Equal(0, h.Publisher.StoredOf(newer.Id));

        await h.StepAsync(h.Options.KickEvery);
        Assert.Equal(2, h.Publisher.StoredOf(second.Id));
        Assert.Equal(1, h.Publisher.StoredOf(newer.Id));
    }

    [Fact]
    public async Task FailedResend_HoldsANewerEnvelopeOfItsLane()
    {
        var h = new OutboxHarness();
        var first = await h.AddAsync();
        await h.PassAsync();
        h.Advance(h.Options.ResendAfter);
        h.Publisher.FailNext = 1;
        await h.PassAsync();
        var newer = await h.AddAsync();
        await h.PassAsync();
        Assert.Equal(0, h.Publisher.StoredOf(newer.Id));

        await h.StepAsync(h.Options.Backoff(1));
        Assert.Equal(2, h.Publisher.StoredOf(first.Id));
        Assert.Equal(1, h.Publisher.StoredOf(newer.Id));
    }
}
