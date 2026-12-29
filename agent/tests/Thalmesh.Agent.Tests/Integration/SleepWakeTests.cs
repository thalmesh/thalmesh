using System.Diagnostics;
using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Nats;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;
using Xunit.Abstractions;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Sleep on real servers: one side of the leaf is frozen with SIGSTOP (sockets stay open, nothing answers), mail is
/// sent meanwhile, and when that side is back all of it arrives, in order and once, within seconds.
/// </summary>
[Collection("nats-servers")]
public sealed class SleepWakeTests(ITestOutputHelper output)
{
    private const string Scope = "scope-a";
    private static readonly TimeSpan CatchUp = TimeSpan.FromSeconds(20);
    private static readonly Dictionary<string, string> Mailboxes = new() { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" };

    [Fact(Timeout = 120_000)]
    public async Task ANodeThatSlept_CatchesUpInOrderAndDropsDuplicatesById()
    {
        await using var mesh = await RenderedMesh.StartAsync(hubs: 1, Mailboxes);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var (a, b) = await StartBothAsync(mesh, cts.Token);
        var hostA = await mesh.ConnectAsync("node-a", mesh.Nodes["node-a"].Keys.Host, "_INBOX_host");
        var inboxB = await LocalInAsync(mesh, cts.Token);
        await SendAsync(hostA, 0);
        Assert.Equal(["note 0"], await ReadAsync(inboxB, 1, CatchUp, cts.Token));

        await Until(async () => (await a.Runtime.Outbox.StatusAsync()).Total == 0, "the ack of the first note");

        var node = mesh.Nodes["node-b"].Server;
        node.Suspend();
        await Until(() => mesh.Hubs[0].Log().Contains("Stale", StringComparison.Ordinal), "the hub to drop the sleeping node's leaf");
        for (var i = 1; i <= 5; i++)
        {
            await SendAsync(hostA, i);
        }

        await Until(async () => (await a.Runtime.Outbox.StatusAsync()).AwaitingAck == 5, "five notes stored on the hub");
        await CopyMailAsync(mesh.Hubs[0], last: 5, cts.Token);

        node.Resume();
        var awake = Stopwatch.StartNew();
        Assert.Equal(Notes(1, 5), await ReadAsync(inboxB, 5, CatchUp, cts.Token));
        output.WriteLine($"caught up {awake.Elapsed.TotalSeconds:0.0} s after the wake");
        await Until(async () => (await a.Runtime.Outbox.StatusAsync()).Total == 0, "the acks to empty node-a's outbox");
        await Until(() => b.Runtime.Receiver.Counters.Duplicates >= 5, "the five copies to be dropped");
        Assert.Equal(6, b.Runtime.Receiver.Counters.Filed);
        Assert.Empty(await ReadAsync(inboxB, 1, TimeSpan.FromSeconds(2), cts.Token));
        await cts.CancelAsync();
    }

    [Fact(Timeout = 120_000)]
    public async Task MailQueuedWhileTheHubSleeps_GoesOutWhenItIsBackAndNotAtTheNextRetry()
    {
        await using var mesh = await RenderedMesh.StartAsync(hubs: 1, Mailboxes);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var (a, _) = await StartBothAsync(mesh, cts.Token);
        var hostA = await mesh.ConnectAsync("node-a", mesh.Nodes["node-a"].Keys.Host, "_INBOX_host");
        var inboxB = await LocalInAsync(mesh, cts.Token);

        mesh.Hubs[0].Suspend();
        var frozen = Stopwatch.StartNew();
        for (var i = 1; i <= 5; i++)
        {
            await SendAsync(hostA, i);
        }

        // The rendered pings (5 s, 2 out) end the half-open leaf; without them it stays for minutes.
        await Until(() => a.Monitor.ConnectedHub(Scope) == -1, "node-a to notice the dead leaf");
        output.WriteLine($"dead leaf noticed after {frozen.Elapsed.TotalSeconds:0.0} s");
        Assert.True(frozen.Elapsed < TimeSpan.FromSeconds(20), "ping window: " + frozen.Elapsed);

        // Killed, so that what the frozen hub still had in its socket buffers is gone, as after a real outage. After
        // the fourth failed try the next one is 16 s away.
        mesh.Hubs[0].Stop();
        await Until(async () => (await a.Runtime.Outbox.EntriesAsync()).Max(e => e.Attempts) >= 4, "a long publish backoff");
        Assert.Equal(5, (await a.Runtime.Outbox.StatusAsync()).Unsent);

        await mesh.Hubs[0].RestartAsync();
        var awake = Stopwatch.StartNew();
        Assert.Equal(Notes(1, 5), await ReadAsync(inboxB, 5, TimeSpan.FromSeconds(10), cts.Token));
        output.WriteLine($"delivered {awake.Elapsed.TotalSeconds:0.0} s after the hub came back");
        await Until(async () => (await a.Runtime.Outbox.StatusAsync()).Total == 0, "the acks to empty node-a's outbox");
        await cts.CancelAsync();
    }

    private static string[] Notes(int from, int to) => [.. Enumerable.Range(from, to - from + 1).Select(i => "note " + i)];

    private static async Task<(MeshAgent A, MeshAgent B)> StartBothAsync(RenderedMesh mesh, CancellationToken ct)
    {
        var a = await MeshAgent.StartAsync(mesh, "node-a", ["h1"], ct);
        var b = await MeshAgent.StartAsync(mesh, "node-b", ["h1"], ct);
        await Until(() => a.Monitor.ConnectedHub(Scope) == 0 && b.Monitor.ConnectedHub(Scope) == 0, "both leafs on h1");
        return (a, b);
    }

    private static async Task SendAsync(NatsConnection host, int i)
    {
        var body = new Body
        {
            Kind = "assistant.note",
            Lane = "main",
            Destination = new Destination { Mailbox = Mailboxes["node-b"] },
            Payload = new AssistantNote { Text = "note " + i }.ToByteString(),
        };
        await host.RequestAsync<byte[], byte[]>("local.v1.out.scope-a.assistant.note", body.ToByteArray());
    }

    // Stores the last mails to node-b a second time, without the message id the hub would drop them by.
    private static async Task CopyMailAsync(NatsServerProcess hub, int last, CancellationToken ct)
    {
        await using var hubsvc = new NatsConnection(NatsOpts.Default with { Url = hub.Url, AuthOpts = NatsAuthOpts.Default with { Username = "hubsvc", Password = "hubsvc" } });
        var js = new NatsJSContext(hubsvc);
        var subject = "scope-a.node." + Mailboxes["node-b"] + ".in";
        var consumer = await js.CreateOrUpdateConsumerAsync("MAIL", new ConsumerConfig("copy") { FilterSubject = subject, AckPolicy = ConsumerConfigAckPolicy.None }, ct);
        var mails = new List<byte[]>();
        await foreach (var msg in consumer.FetchNoWaitAsync(new NatsJSFetchOpts { MaxMsgs = 100 }, NatsRawSerializer<byte[]>.Default, ct))
        {
            mails.Add(msg.Data!);
        }

        foreach (var mail in mails.TakeLast(last))
        {
            (await js.PublishAsync(subject, mail, NatsRawSerializer<byte[]>.Default, cancellationToken: ct)).EnsureSuccess();
        }
    }

    private static async Task<INatsJSConsumer> LocalInAsync(RenderedMesh mesh, CancellationToken ct)
    {
        var host = await mesh.ConnectAsync("node-b", mesh.Nodes["node-b"].Keys.Host, "_INBOX_host");
        return await new NatsJSContext(host).CreateOrUpdateConsumerAsync("LOCAL_IN", new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit }, ct);
    }

    private static async Task<List<string>> ReadAsync(INatsJSConsumer consumer, int count, TimeSpan wait, CancellationToken ct)
    {
        var texts = new List<string>();
        var clock = Stopwatch.StartNew();
        while (texts.Count < count && clock.Elapsed < wait)
        {
            await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 1, Expires = TimeSpan.FromSeconds(1) }, NatsRawSerializer<byte[]>.Default, ct))
            {
                await msg.AckAsync(cancellationToken: ct);
                texts.Add(AssistantNote.Parser.ParseFrom(Body.Parser.ParseFrom(msg.Data).Payload).Text);
            }
        }

        return texts;
    }

    private static Task Until(Func<bool> condition, string what) => Until(() => Task.FromResult(condition()), what);

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "waited for " + what);
            await Task.Delay(200);
        }
    }
}
