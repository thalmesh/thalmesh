using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Config;

/// <summary>
/// A hub server rendered from the roster, on loopback, with a node linked as a leaf and an app on WebSocket: what the
/// generated permissions allow works, and another node's mailbox stays closed.
/// </summary>
public sealed class LoopbackPermissionTests
{
    [Fact]
    public async Task NodeThroughLeafAndAppOverWebSocketUseOnlyTheirOwnMailboxes()
    {
        await using var s = await LoopbackScope.RequireAsync(
            ("node-n", DeviceKind.Node, []),
            ("node-m", DeviceKind.Node, ["assistant"]),
            ("app-1", DeviceKind.App, []));

        var (url, agentKey) = await s.StartNodeServerAsync("node-n");
        await s.WaitLeafAsync("node-n");
        var agent = await s.ConnectAgentAsync(url, agentKey, "node-n");
        var js = new NatsJSContext(agent, new NatsJSOpts(agent.Opts, domain: LoopbackScope.Domain));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // The node sends to the app's mailbox and gets the hub's PubAck back through the leaf.
        var ack = await js.PublishAsync(
            MailNames.MailboxSubject(LoopbackScope.Scope, s.Mailboxes["app-1"]),
            "sealed-1"u8.ToArray(),
            headers: new NatsHeaders { ["Nats-Msg-Id"] = "00112233445566778899aabbccddeeff" },
            cancellationToken: cts.Token);
        ack.EnsureSuccess();

        // The app pulls it over WebSocket from its own consumer.
        var app = await s.ConnectAsUserAsync("app-1", s.WebSocketUrl);
        var appJs = new NatsJSContext(app);
        var appConsumer = await appJs.GetConsumerAsync("MAIL", MailNames.MailboxConsumer(s.Mailboxes["app-1"]), cts.Token);
        var got = await appConsumer.NextAsync<byte[]>(cancellationToken: cts.Token);
        Assert.NotNull(got);
        Assert.Equal("sealed-1"u8.ToArray(), got!.Data);
        await got!.AckAsync(cancellationToken: cts.Token);

        // The app answers to the node's mailbox; the node pulls it through the leaf, under the hub's domain.
        var appAck = await appJs.PublishAsync(
            MailNames.MailboxSubject(LoopbackScope.Scope, s.Mailboxes["node-n"]),
            "sealed-2"u8.ToArray(),
            cancellationToken: cts.Token);
        appAck.EnsureSuccess();
        var mine = await js.GetConsumerAsync("MAIL", MailNames.MailboxConsumer(s.Mailboxes["node-n"]), cts.Token);
        var back = await mine.NextAsync<byte[]>(cancellationToken: cts.Token);
        Assert.NotNull(back);
        Assert.Equal("sealed-2"u8.ToArray(), back!.Data);
        await back!.AckAsync(cancellationToken: cts.Token);

        // Another node's consumer stays closed. Through an honest leaf the node server withholds the request, so it
        // fails at once with no responders (a malicious node server gets a permission violation: Abuse tests).
        var other = MailNames.MailboxConsumer(s.Mailboxes["node-m"]);
        await Assert.ThrowsAsync<NatsNoRespondersException>(async () => await js.GetConsumerAsync("MAIL", other, Short()));
        await Assert.ThrowsAsync<NatsNoRespondersException>(async () => await js.DeleteStreamAsync("MAIL", Short()));

        // An app gets the hub's permission violation.
        var violations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        app.ServerError += (_, e) =>
        {
            violations.Enqueue(e.Error);
            return ValueTask.CompletedTask;
        };
        // The request itself gets no answer (cancelled, or the client's own JetStream timeout, whichever comes first);
        // what counts is the server's permission violation below.
        var noAnswer = await Assert.ThrowsAnyAsync<Exception>(async () => await appJs.GetConsumerAsync("MAIL", other, Short()));
        Assert.True(noAnswer is OperationCanceledException or NatsJSApiNoResponseException, noAnswer.ToString());
        for (var i = 0; i < 100 && violations.IsEmpty; i++)
        {
            await Task.Delay(20);
        }

        Assert.Contains(violations, v => v.Contains("Permissions Violation for Publish to", StringComparison.Ordinal)
            && v.Contains("CONSUMER.INFO.MAIL." + other, StringComparison.Ordinal));
        Assert.Equal(2, (await new NatsJSContext(s.Service).GetStreamAsync("MAIL")).Info.State.Messages);
        if (Environment.GetEnvironmentVariable("THALMESH_HUB_LOG") is { } logPath)
        {
            await File.WriteAllTextAsync(logPath, s.Hub.Log);
        }
    }

    private static CancellationToken Short() => new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token;
}
