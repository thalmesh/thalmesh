using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// A node server run from the rendered config with real nkeys, leafed to two independent hubs: the local client's
/// permissions hold, and after the preferred hub goes down and comes back the fail-back monitor brings the leaf home
/// with one disconnect.
/// </summary>
[Collection("nats-servers")]
public sealed class RenderedNodeTests
{
    [Theory]
    [InlineData("_INBOX_other.x")]
    [InlineData("_INBOX_host.x")]
    [InlineData("$KV.OUTBOX.scope-a.00")]
    [InlineData("$JS.API.STREAM.INFO.KV_OUTBOX")]
    [InlineData("$JS.API.STREAM.CREATE.MINE")]
    [InlineData("$JS.API.STREAM.PURGE.LOCAL_IN")]
    [InlineData("$JS.API.CONSUMER.CREATE.LOCAL_IN.other")]
    [InlineData("$JS.API.CONSUMER.MSG.NEXT.LOCAL_IN.other")]
    [InlineData("$SYS.REQ.SERVER.PING")]
    [InlineData("local.v1.in.scope-a.assistant.note")]
    public async Task ALocalClient_MayNotPublishOutsideTheLocalApi(string subject)
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var host = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        var errors = await host.PublishAsync(subject);
        Assert.Equal(["-ERR 'Permissions Violation for Publish to \"" + subject + "\"'"], errors);
    }

    [Theory]
    [InlineData("_INBOX_other.>")]
    [InlineData("_INBOX.>")]
    [InlineData("$KV.>")]
    [InlineData("$SYS.>")]
    [InlineData("$JS.API.>")]
    [InlineData("local.v1.in.>")]
    [InlineData("local.v1.out.>")]
    [InlineData(">")]
    public async Task ALocalClient_MayNotSubscribeOutsideItsInboxAndEvents(string subject)
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var host = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        var errors = await host.SubscribeAsync(subject);
        Assert.Equal(["-ERR 'Permissions Violation for Subscription to \"" + subject + "\"'"], errors);
    }

    [Fact]
    public async Task OnlyTheHubClient_MayAskForALeaseSignature()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var host = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        Assert.Equal(["-ERR 'Permissions Violation for Publish to \"local.v1.ctl.lease.sign\"'"], await host.PublishAsync("local.v1.ctl.lease.sign"));
        await using var hub = await RawNatsClient.ConnectAsync(node.Server.Port, node.Hub);
        Assert.Empty(await hub.PublishAsync("local.v1.ctl.lease.sign"));
    }

    [Fact]
    public async Task ALocalClient_MayUseTheLocalApi()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var agent = await node.ConnectAsync(node.Agent);
        await using var agentState = await node.ConnectAsync(node.AgentState);
        await NodeStorage.OpenAsync(new NatsJSContext(agentState), new NatsJSContext(agent));

        await using var raw = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        Assert.Empty(await raw.PublishAsync("local.v1.out.scope-a.assistant.note"));
        Assert.Empty(await raw.PublishAsync("local.v1.ctl.status"));
        Assert.Empty(await raw.SubscribeAsync("_INBOX_host.x"));
        Assert.Empty(await raw.SubscribeAsync("local.v1.evt.delivery.scope-a"));

        await using var host = await node.ConnectAsync(node.Host, "_INBOX_host");
        var consumer = await LocalInConsumer.CreateAsync(new NatsJSContext(host), new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit });
        Assert.Equal("host", consumer.Info.Name);
    }

    // A handler-named durable (host-<handler>) is listed per client and works as a durable pull on a real server;
    // a durable that is not listed is refused.
    [Fact]
    public async Task AHandlerNamedDurable_PullsFromLocalIn()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var agent = await node.ConnectAsync(node.Agent);
        await using var agentState = await node.ConnectAsync(node.AgentState);
        await NodeStorage.OpenAsync(new NatsJSContext(agentState), new NatsJSContext(agent));
        await new NatsJSContext(agent).PublishAsync("local.v1.in.scope-a.assistant.note", new byte[] { 7 });

        await using var host = await node.ConnectAsync(node.Host, "_INBOX_host");
        var js = new NatsJSContext(host);
        var consumer = await LocalInConsumer.CreateAsync(js, new ConsumerConfig("host-inbox")
        {
            AckPolicy = ConsumerConfigAckPolicy.Explicit,
            FilterSubject = "local.v1.in.scope-a.assistant.>",
        });
        var got = new List<byte[]>();
        await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 1, Expires = TimeSpan.FromSeconds(2) }, NATS.Client.Core.NatsRawSerializer<byte[]>.Default))
        {
            got.Add(msg.Data!);
            await msg.AckAsync();
        }

        Assert.Equal([7], got.Single());
        await using var raw = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        Assert.NotEmpty(await raw.PublishAsync("$JS.API.CONSUMER.CREATE.LOCAL_IN.host-other"));
        Assert.Empty(await raw.PublishAsync("$JS.API.CONSUMER.MSG.NEXT.LOCAL_IN.host-inbox"));
    }

    [Fact]
    public async Task ABodyWithAnUnknownSigner_HasNoSignerHeader()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var agent = await node.ConnectAsync(node.Agent);
        await using var agentState = await node.ConnectAsync(node.AgentState);
        await NodeStorage.OpenAsync(new NatsJSContext(agentState), new NatsJSContext(agent));
        var key = new string('a', 32);
        var delivery = new LocalInDelivery(new NatsJSContext(agent));
        Assert.True(await delivery.DeliverAsync("scope-a", "assistant.note", "node-b", string.Empty, "01", [1], CancellationToken.None));
        Assert.True(await delivery.DeliverAsync("scope-a", "assistant.note", "node-b", key, "02", [2], CancellationToken.None));

        await using var host = await node.ConnectAsync(node.Host, "_INBOX_host");
        var consumer = await LocalInConsumer.CreateAsync(new NatsJSContext(host), new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit });
        var signers = new List<string?>();
        await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 2, Expires = TimeSpan.FromSeconds(5) }, NATS.Client.Core.NatsRawSerializer<byte[]>.Default))
        {
            signers.Add(msg.Headers?.TryGetValue(LocalInDelivery.SignerKeyIdHeader, out var value) == true ? value.ToString() : null);
            await msg.AckAsync();
        }

        Assert.Equal([null, key], signers);
    }

    [Fact]
    public async Task TheSameNodeAndEnvelopeIdInTwoScopes_AreTwoMessages_ARepeatInOneIsNot()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        await using var agent = await node.ConnectAsync(node.Agent);
        await using var agentState = await node.ConnectAsync(node.AgentState);
        await NodeStorage.OpenAsync(new NatsJSContext(agentState), new NatsJSContext(agent));
        var delivery = new LocalInDelivery(new NatsJSContext(agent));
        foreach (var scope in new[] { "scope-a", "scope-b", "scope-b" })
        {
            Assert.True(await delivery.DeliverAsync(scope, "assistant.note", "node-b", string.Empty, "01", [1], CancellationToken.None));
        }

        await using var host = await node.ConnectAsync(node.Host, "_INBOX_host");
        var consumer = await LocalInConsumer.CreateAsync(new NatsJSContext(host), new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit });
        var subjects = new List<string>();
        await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 3, Expires = TimeSpan.FromSeconds(2) }, NATS.Client.Core.NatsRawSerializer<byte[]>.Default))
        {
            subjects.Add(msg.Subject);
            await msg.AckAsync();
        }

        Assert.Equal(["local.v1.in.scope-a.assistant.note", "local.v1.in.scope-b.assistant.note"], subjects);
    }

    [Fact]
    public async Task AfterThePreferredHubComesBack_TheLeafReturnsToItWithOneDisconnect()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 2);
        var changes = new List<string>();
        var monitor = new FailBackMonitor(
            node.Config,
            new MonitorLeafStatus(new HttpClient(), node.Config.Settings.Monitor),
            new TcpHubProbe(TimeSpan.FromSeconds(1)),
            new SignalReloader(node.Config.Settings.PidFile),
            TimeProvider.System,
            s =>
            {
                lock (changes)
                {
                    changes.Add(s);
                }
            },
            new FailBackOptions { CheckEvery = TimeSpan.FromMilliseconds(200), Settle = TimeSpan.FromSeconds(3) });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var loop = Task.Run(() => monitor.RunAsync(cts.Token));
        var samples = new HubSamples(monitor, "scope-a");
        var sampler = samples.RunAsync(cts.Token);

        await Until(() => monitor.ConnectedHub("scope-a") == 0, "leaf on h1");
        node.Hubs[0].Stop();
        await Until(() => monitor.ConnectedHub("scope-a") == 1, "leaf moved to h2");
        await node.Hubs[0].RestartAsync();
        await Until(() => monitor.ConnectedHub("scope-a") == 0, "leaf back on h1");
        var backAt = samples.Count;
        await Task.Delay(TimeSpan.FromSeconds(6));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
        await sampler;

        // The first observation, the move to h2 and the return to h1; no drop after the return.
        lock (changes)
        {
            Assert.Equal(["scope-a", "scope-a", "scope-a"], changes);
        }

        Assert.All(samples.From(backAt), s => Assert.Equal(0, s));
        Assert.Equal(1, monitor.Totals.Succeeded);
        var urls = node.Config.Settings.Scopes[0].HubLeafUrls;
        Assert.Contains("urls: [\"" + urls[0] + "/\", \"" + urls[1] + "/\"]", await File.ReadAllTextAsync(node.Config.Path));
    }

    [Fact]
    public async Task APreferredHubThatRefusesTheLeaf_CostsLittleUptime()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 2, refuseOnFirst: true);
        var monitor = new FailBackMonitor(
            node.Config,
            new MonitorLeafStatus(new HttpClient(), node.Config.Settings.Monitor),
            new TcpHubProbe(TimeSpan.FromSeconds(1)),
            new SignalReloader(node.Config.Settings.PidFile),
            TimeProvider.System,
            _ => { },
            new FailBackOptions { CheckEvery = TimeSpan.FromMilliseconds(200), Settle = TimeSpan.FromSeconds(3) });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var loop = Task.Run(() => monitor.RunAsync(cts.Token));
        await Until(() => monitor.ConnectedHub("scope-a") == 1, "leaf on h2");
        var samples = new HubSamples(monitor, "scope-a");
        var sampler = samples.RunAsync(cts.Token);
        await Task.Delay(TimeSpan.FromSeconds(40));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
        await sampler;

        // Attempts back off (3 s, then 6, 12, 24 s apart), so at most four fit in 40 s, none succeeds, and the leaf
        // stays on h2 for most of the time.
        var all = samples.From(0);
        var onH2 = all.Count(s => s == 1) / (double)all.Count;
        Assert.InRange(monitor.Totals.Attempts, 1, 4);
        Assert.Equal(0, monitor.Totals.Succeeded);
        Assert.True(onH2 >= 0.7, "share of time on h2: " + onH2);
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("waited for " + what);
            }

            await Task.Delay(100);
        }
    }
}
