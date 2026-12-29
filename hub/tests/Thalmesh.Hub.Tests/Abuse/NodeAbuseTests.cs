using Thalmesh.Hub.Config;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Abuse;

/// <summary>
/// A node that runs a malicious server on its side of the leaf link, sending what its permissions forbid. The hub
/// must answer -ERR 'Permissions Violation for Publish to ...' and close the link, and nothing may change.
/// </summary>
public sealed class NodeAbuseTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("$KV.ROSTER.epoch.node-n")]
    [InlineData("$KV.LEASE.role.assistant")]
    [InlineData("$KV.ROSTER.revoked.00112233445566778899aabbccddeeff")]
    public async Task RollupOnAKvKeyIsAPermissionViolation(string subject)
    {
        await using var s = await AbuseFixture.StartAsync();
        var before = await AbuseFixture.CountsAsync(s);
        await using var leaf = await RawLeafClient.ConnectAsync(s.Settings.LeafListen, s.Keys["node-n"], "evil-n");
        await leaf.SendAsync(subject, null, "x"u8.ToArray(), "Nats-Rollup: all");
        await AssertViolationAsync(leaf, subject);
        Assert.Equal(before, await AbuseFixture.CountsAsync(s));
    }

    [Theory]
    [InlineData("$JS.API.CONSUMER.MSG.NEXT.MAIL.mb-{0}")]
    [InlineData("$JS.hub-hub-p.API.CONSUMER.MSG.NEXT.MAIL.mb-{0}")]
    [InlineData("$JS.hub-hub-p.API.CONSUMER.INFO.MAIL.mb-{0}")]
    [InlineData("$JS.ACK.MAIL.mb-{0}.1.1.1.1700000000000000000.0")]
    [InlineData("$JS.hub-hub-p.API.CONSUMER.MSG.NEXT.MAIL.role-assistant")]
    [InlineData("$JS.hub-hub-p.API.STREAM.PURGE.MAIL")]
    [InlineData("$JS.hub-hub-p.API.CONSUMER.DELETE.MAIL.mb-{0}")]
    public async Task AnotherNodesConsumerIsAPermissionViolation(string pattern)
    {
        await using var s = await AbuseFixture.StartAsync();
        var subject = string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, s.Mailboxes[AbuseFixture.Victim]);
        var before = await AbuseFixture.CountsAsync(s);
        await using var leaf = await RawLeafClient.ConnectAsync(s.Settings.LeafListen, s.Keys["node-n"], "evil-n");
        await leaf.SendAsync(subject, MailNames.InboxPrefix(s.Mailboxes["node-n"]) + ".x", "{\"batch\":1}"u8.ToArray());
        await AssertViolationAsync(leaf, subject);
        Assert.Equal(before, await AbuseFixture.CountsAsync(s));
        Assert.Contains(MailNames.MailboxConsumer(s.Mailboxes[AbuseFixture.Victim]), await s.Mail.ConsumerNamesAsync());
    }

    /// <summary>
    /// The server checks the subject of a leaf message, never its reply subject, so a JetStream request on the node's
    /// own allowed subject with its reply aimed at $KV is accepted. What makes it harmless is that ROSTER and LEASE
    /// are not in the scope account: no stream there captures $KV, and nothing changes.
    /// </summary>
    [Fact]
    public async Task AJetStreamReplyAimedAtKvLandsNowhere()
    {
        await using var s = await AbuseFixture.StartAsync();
        var before = await AbuseFixture.CountsAsync(s);
        await using var leaf = await RawLeafClient.ConnectAsync(s.Settings.LeafListen, s.Keys["node-n"], "evil-n");
        var own = $"$JS.hub-hub-p.API.CONSUMER.INFO.MAIL.mb-{s.Mailboxes["node-n"]}";
        await leaf.SendAsync(own, "$KV.ROSTER.revoked.00112233445566778899aabbccddeeff", []);
        await leaf.SendAsync(own, "$KV.LEASE.role.assistant", []);
        var (error, closed) = await leaf.ReadOutcomeAsync(TimeSpan.FromSeconds(1));
        Assert.Null(error);
        Assert.False(closed);
        Assert.Equal(before, await AbuseFixture.CountsAsync(s));
        Assert.DoesNotContain(await AbuseFixture.ScopeStreamSubjectsAsync(s), x => x.StartsWith("$KV", StringComparison.Ordinal));
    }

    private static async Task AssertViolationAsync(RawLeafClient leaf, string subject)
    {
        var (error, closed) = await leaf.ReadOutcomeAsync(Wait);
        Assert.NotNull(error);
        Assert.Contains("Permissions Violation for Publish to", error);

        // The hub reports a domain-form subject after mapping it to its own API subject.
        var mapped = subject.Replace("$JS.hub-hub-p.API.", "$JS.API.", StringComparison.Ordinal);
        Assert.True(error!.Contains(subject, StringComparison.Ordinal) || error.Contains(mapped, StringComparison.Ordinal), error);
        Assert.True(closed, "the hub must close the link after a violation");
    }
}
