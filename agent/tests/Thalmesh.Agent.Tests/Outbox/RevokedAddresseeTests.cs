using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>
/// Mail added for a node whose key the roster says is revoked is dropped as it comes (contracts 1.8): a send that
/// resolved its addressee before a reload must not slip past the sweep that came after.
/// </summary>
public sealed class RevokedAddresseeTests
{
    [Fact]
    public async Task AnEntryForARevokedNode_IsDroppedAtOnce()
    {
        var h = new OutboxHarness();
        await h.Sender.SetRevokedAsync("scope-a", new HashSet<string> { "node-b" });

        var entry = await h.AddAsync();

        Assert.Empty(await h.Sender.EntriesAsync());
        Assert.Null(await h.GetAsync(entry.Id));
        Assert.Equal([DeliveryPhase.Dropped], h.Events.PhasesOf(entry.Id));
    }

    [Fact]
    public async Task AfterTheNodeIsBack_EntriesAreKeptAgain()
    {
        var h = new OutboxHarness();
        await h.Sender.SetRevokedAsync("scope-a", new HashSet<string> { "node-b" });
        await h.Sender.SetRevokedAsync("scope-a", new HashSet<string>());

        var entry = await h.AddAsync();

        Assert.NotNull(await h.GetAsync(entry.Id));
    }
}
