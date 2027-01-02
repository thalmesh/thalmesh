namespace Thalmesh.Agent.Tests.Send;

/// <summary>A key must not outlive a message that was given up without an ack: sending it again has to send.</summary>
public sealed class SendGivenUpTests
{
    private const string Key = "client-1";

    [Fact]
    public async Task An_expired_message_is_sent_again_under_its_key()
    {
        var h = new SendHarness();
        var first = await h.SendAsync(SendHarness.Note(), key: Key);
        h.Clock.Advance(TimeSpan.FromDays(8));
        await h.Outbox.PassAsync();

        var again = await h.SendAsync(SendHarness.Note(), key: Key);

        Assert.NotEqual(first.EnvelopeId, again.EnvelopeId);
        Assert.Single(await h.Outbox.EntriesAsync());
    }

    [Fact]
    public async Task A_message_dropped_for_its_addressee_is_sent_again_under_its_key()
    {
        var h = new SendHarness();
        var first = await h.SendAsync(SendHarness.Note(), key: Key);
        await h.Outbox.DropAddressedToAsync("scope-a", "node-b", "revoked");

        var again = await h.SendAsync(SendHarness.Note(), key: Key);

        Assert.NotEqual(first.EnvelopeId, again.EnvelopeId);
        Assert.Single(await h.Outbox.EntriesAsync());
    }

    [Fact]
    public async Task A_message_dropped_as_it_is_filed_leaves_no_key()
    {
        var h = new SendHarness();
        await h.Outbox.SetRevokedAsync("scope-a", new HashSet<string> { "node-b" });
        var first = await h.SendAsync(SendHarness.Note(), key: Key);
        await h.Outbox.SetRevokedAsync("scope-a", new HashSet<string>());

        var again = await h.SendAsync(SendHarness.Note(), key: Key);

        Assert.NotEqual(first.EnvelopeId, again.EnvelopeId);
        Assert.Single(await h.Outbox.EntriesAsync());
    }

    [Fact]
    public async Task An_acked_message_keeps_its_key()
    {
        var h = new SendHarness();
        var first = await h.SendAsync(SendHarness.Note(), key: Key);
        var id = Convert.ToHexStringLower(first.EnvelopeId);
        Assert.Equal(1, await h.Outbox.AckAsync("scope-a", "node-b", [id]));

        var again = await h.SendAsync(SendHarness.Note(), key: Key);

        Assert.Equal(first.EnvelopeId, again.EnvelopeId);
        Assert.Empty(await h.Outbox.EntriesAsync());
    }
}
