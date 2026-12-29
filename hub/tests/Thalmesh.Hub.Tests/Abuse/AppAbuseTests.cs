using System.Collections.Concurrent;
using NATS.Client.Core;
using Thalmesh.Hub.Config;

namespace Thalmesh.Hub.Tests.Abuse;

/// <summary>An app over WebSocket trying the same: the client gets a PermissionsViolation, and nothing changes.</summary>
public sealed class AppAbuseTests
{
    [Theory]
    [InlineData("$KV.ROSTER.epoch.app-1", "Nats-Rollup")]
    [InlineData("$KV.LEASE.role.assistant", "Nats-Rollup")]
    [InlineData("$JS.API.CONSUMER.MSG.NEXT.MAIL.mb-{0}", null)]
    [InlineData("$JS.API.CONSUMER.INFO.MAIL.mb-{0}", null)]
    [InlineData("$JS.ACK.MAIL.mb-{0}.1.1.1.1700000000000000000.0", null)]
    [InlineData("$JS.API.STREAM.PURGE.MAIL", null)]
    [InlineData("$JS.API.DIRECT.GET.KV_ROSTER", null)]
    public async Task ForbiddenSubjectsAreAPermissionViolation(string pattern, string? header)
    {
        await using var s = await AbuseFixture.StartAsync();
        var subject = string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, s.Mailboxes[AbuseFixture.Victim]);
        var before = await AbuseFixture.CountsAsync(s);
        var app = await s.ConnectAsUserAsync("app-1", s.WebSocketUrl);
        var errors = new ConcurrentQueue<NatsServerErrorEventArgs>();
        app.ServerError += (_, e) =>
        {
            errors.Enqueue(e);
            return ValueTask.CompletedTask;
        };
        var headers = header is null ? null : new NatsHeaders { [header] = "all" };
        await app.PublishAsync(subject, "x"u8.ToArray(), headers: headers, replyTo: MailNames.InboxPrefix(s.Mailboxes["app-1"]) + ".x");
        await app.PingAsync();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (errors.IsEmpty && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Contains(errors, e => e.Error.Contains("Permissions Violation for Publish to", StringComparison.Ordinal)
            && e.Error.Contains(subject, StringComparison.Ordinal));
        Assert.Equal(before, await AbuseFixture.CountsAsync(s));
    }

    [Fact]
    public async Task AReplyAimedAtKvLandsNowhere()
    {
        await using var s = await AbuseFixture.StartAsync();
        var before = await AbuseFixture.CountsAsync(s);
        var app = await s.ConnectAsUserAsync("app-1", s.WebSocketUrl);
        var own = $"$JS.API.CONSUMER.INFO.MAIL.mb-{s.Mailboxes["app-1"]}";
        await app.PublishAsync(own, Array.Empty<byte>(), replyTo: "$KV.ROSTER.revoked.00112233445566778899aabbccddeeff");
        await app.PublishAsync(own, Array.Empty<byte>(), replyTo: "$KV.LEASE.role.assistant");
        await app.PingAsync();
        await Task.Delay(300);
        Assert.Equal(before, await AbuseFixture.CountsAsync(s));
    }
}
