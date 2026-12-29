using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>Contracts 3.4: a sign of life from the addressee resets its backoff and resends at once (paced).</summary>
public sealed class SignOfLifeTests
{
    [Fact]
    public async Task SignOfLife_ResendsAtOnceAndRestartsTheShortInterval()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        await h.StepAsync(TimeSpan.FromMinutes(10));
        await h.StepAsync(TimeSpan.FromMinutes(20));
        await h.StepAsync(TimeSpan.FromMinutes(40));
        Assert.Equal(4, h.Publisher.StoredOf(e.Id));

        await h.StepAsync(TimeSpan.FromMinutes(5));
        await h.Sender.SignOfLifeAsync("scope-a", "node-b");
        await h.PassAsync();
        Assert.Equal(5, h.Publisher.StoredOf(e.Id));
        Assert.Equal(1, (await h.GetAsync(e.Id))!.Resends);

        await h.StepAsync(TimeSpan.FromMinutes(20));
        Assert.Equal(6, h.Publisher.StoredOf(e.Id));
    }

    [Fact]
    public async Task AckFromTheAddressee_KicksItsOtherEntriesPaced()
    {
        var h = new OutboxHarness();
        var a = await h.AddAsync("a");
        var b = await h.AddAsync("b");
        var c = await h.AddAsync("c");
        await h.PassAsync();
        await h.StepAsync(TimeSpan.FromMinutes(3));

        await h.Sender.AckAsync("scope-a", "node-b", [a.Id]);
        await h.PassAsync();
        Assert.Equal((2, 1), (h.Publisher.StoredOf(b.Id), h.Publisher.StoredOf(c.Id)));
        await h.StepAsync(h.Options.KickEvery);
        Assert.Equal(2, h.Publisher.StoredOf(b.Id));
        Assert.Equal(2, h.Publisher.StoredOf(c.Id));
    }

    [Fact]
    public async Task SignOfLife_OfAnotherNodeChangesNothing()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        await h.Sender.SignOfLifeAsync("scope-a", "node-c");
        await h.Sender.SignOfLifeAsync("work", "node-b");
        await h.StepAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, h.Publisher.StoredOf(e.Id));
    }

    [Fact]
    public async Task SignOfLife_DoesNotResendAOnceRequest()
    {
        var h = new OutboxHarness();
        var once = await h.AddAsync(tweak: x => x with { Once = true });
        await h.PassAsync();
        await h.Sender.SignOfLifeAsync("scope-a", "node-b");
        await h.StepAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, h.Publisher.StoredOf(once.Id));
    }

    [Fact]
    public async Task RevokedAddressee_EntriesAreDroppedAndReported()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        var other = await h.AddAsync(tweak: x => x with { AddressedTo = "node-c" });
        await h.PassAsync();

        Assert.Equal(1, await h.Sender.DropAddressedToAsync("scope-a", "node-b", "revoked"));
        Assert.Null(await h.GetAsync(e.Id));
        Assert.NotNull(await h.GetAsync(other.Id));
        var state = await h.Sender.StateAsync("scope-a", e.Id);
        Assert.Equal((DeliveryPhase.Dropped, "revoked"), (state.Phase, state.Reason));
    }
}
