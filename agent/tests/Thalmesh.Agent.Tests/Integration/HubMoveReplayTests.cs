using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Independent hubs: an envelope stored only on h1 is lost with h1. When the sender's leaf moves to h2, the leaf
/// monitor reports it and the outbox replays at once, so the receiver gets the envelope from h2 within seconds and
/// not at the next 10-minute resend.
/// </summary>
[Collection("nats-servers")]
public sealed class HubMoveReplayTests
{
    private const string Scope = "scope-a";
    private static readonly Dictionary<string, string> Mailboxes = new() { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" };

    [Fact]
    public async Task WhenTheLeafMovesToAnotherHub_TheOutboxReplaysThere()
    {
        await using var mesh = await RenderedMesh.StartAsync(hubs: 2, Mailboxes);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var a = await StartAgentAsync(mesh, "node-a", cts.Token);
        var hostA = await mesh.ConnectAsync("node-a", mesh.Nodes["node-a"].Keys.Host, "_INBOX_host");
        await Until(() => a.Monitor.ConnectedHub(Scope) == 0, "node-a on h1");

        var body = new Body
        {
            Kind = "assistant.note",
            Lane = "main",
            Destination = new Destination { Mailbox = Mailboxes["node-b"] },
            Payload = new AssistantNote { Text = "check" }.ToByteString(),
        };
        await hostA.RequestAsync<byte[], byte[]>("local.v1.out.scope-a.assistant.note", body.ToByteArray());
        await Until(() => a.Runtime.Outbox.StatusAsync().Result.AwaitingAck == 1, "the note stored on h1");

        mesh.Hubs[0].Stop();
        await Until(() => a.Monitor.ConnectedHub(Scope) == 1, "node-a's leaf on h2");

        using var bCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        var b = await StartAgentAsync(mesh, "node-b", bCts.Token);
        var note = await ReadLocalInAsync(await mesh.ConnectAsync("node-b", mesh.Nodes["node-b"].Keys.Host, "_INBOX_host"), cts.Token);
        Assert.Equal("check", AssistantNote.Parser.ParseFrom(note.Payload).Text);
        await Until(() => a.Runtime.Outbox.StatusAsync().Result.Total == 0, "node-b's ack to empty node-a's outbox via h2");
        Assert.True((await a.Runtime.Outbox.StatusAsync()).Counters.Resent >= 1);
        await cts.CancelAsync();
    }

    // Negative control: the same run with the replay switched off. The note sits on the dead h1, and the next resend
    // is ten minutes away, so nothing reaches node-b in the window the test above needs.
    [Fact]
    public async Task WithoutTheReplay_TheNoteWaitsOnTheDeadHub()
    {
        await using var mesh = await RenderedMesh.StartAsync(hubs: 2, Mailboxes);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var a = await StartAgentAsync(mesh, "node-a", cts.Token, replay: false);
        var hostA = await mesh.ConnectAsync("node-a", mesh.Nodes["node-a"].Keys.Host, "_INBOX_host");
        await Until(() => a.Monitor.ConnectedHub(Scope) == 0, "node-a on h1");
        await hostA.RequestAsync<byte[], byte[]>("local.v1.out.scope-a.assistant.note", Note().ToByteArray());
        await Until(() => a.Runtime.Outbox.StatusAsync().Result.AwaitingAck == 1, "the note stored on h1");

        mesh.Hubs[0].Stop();
        await Until(() => a.Monitor.ConnectedHub(Scope) == 1, "node-a's leaf on h2");
        await StartAgentAsync(mesh, "node-b", cts.Token);
        var host = await mesh.ConnectAsync("node-b", mesh.Nodes["node-b"].Keys.Host, "_INBOX_host");
        Assert.Equal(0UL, await MostInLocalInAsync(host, TimeSpan.FromSeconds(10), cts.Token));
        var held = Assert.Single(await a.Runtime.Outbox.EntriesAsync());
        Assert.Equal(1u, held.Attempts);
        await cts.CancelAsync();
    }

    private static Body Note() => new()
    {
        Kind = "assistant.note",
        Lane = "main",
        Destination = new Destination { Mailbox = Mailboxes["node-b"] },
        Payload = new AssistantNote { Text = "check" }.ToByteString(),
    };

    private static Task<MeshAgent> StartAgentAsync(RenderedMesh mesh, string node, CancellationToken ct, bool replay = true) =>
        MeshAgent.StartAsync(mesh, node, ["h1", "h2"], ct, replay);

    private static Task<Body> ReadLocalInAsync(NatsConnection host, CancellationToken ct) => ReadLocalInAsync(host, TimeSpan.FromSeconds(30), ct);

    private static async Task<Body> ReadLocalInAsync(NatsConnection host, TimeSpan wait, CancellationToken ct)
    {
        var consumer = await LocalInConsumer.CreateAsync(new NatsJSContext(host), new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit }, ct);
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 1, Expires = TimeSpan.FromSeconds(1) }, NatsRawSerializer<byte[]>.Default, ct))
            {
                await msg.AckAsync(cancellationToken: ct);
                return Body.Parser.ParseFrom(msg.Data);
            }
        }

        throw new TimeoutException("nothing reached node-b's LOCAL_IN");
    }

    // The most messages node-b's LOCAL_IN held while watched for the given time, read from the stream's state (no
    // consumer, so nothing depends on one fetch's timing). A read that fails under load is retried; at least five
    // must succeed, or the check proves nothing.
    private static async Task<ulong> MostInLocalInAsync(NatsConnection host, TimeSpan watch, CancellationToken ct)
    {
        var js = new NatsJSContext(host);
        var most = 0UL;
        var reads = 0;
        var deadline = DateTime.UtcNow + watch;
        while (DateTime.UtcNow < deadline || reads < 5)
        {
            try
            {
                var stream = await js.GetStreamAsync("LOCAL_IN", cancellationToken: ct);
                most = Math.Max(most, (ulong)stream.Info.State.Messages);
                reads++;
            }
            catch (Exception e) when (e is NatsJSException or NatsNoRespondersException)
            {
                // Retried: a slow server under load, or JetStream not answering yet, is not the claim under test.
            }

            await Task.Delay(500, ct);
        }

        return most;
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("waited for " + what);
            }

            await Task.Delay(200);
        }
    }
}
