using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// The end-to-end run on real nats-servers with step 3's real seal, open and verified rosters: what crosses the
/// hub is sealed with HPKE and signed, and node-b's handler still gets the note and node-a's outbox empties.
/// </summary>
[Collection("nats-servers")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RealCryptoEndToEndTests
{
    private const string MailboxA = "mbx0000000000a";
    private const string MailboxB = "mbx0000000000b";

    [Fact]
    public async Task ARealSealedNoteCrossesTheHubAndIsAcked()
    {
        var mailboxes = new Dictionary<string, string> { ["node-a"] = MailboxA, ["node-b"] = MailboxB };
        using var scope = new RealScope(mailboxes, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await using var mesh = await MeshTopology.StartAsync(mailboxes);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var a = await StartAgentAsync(mesh, scope, "node-a", cts.Token);
        await StartAgentAsync(mesh, scope, "node-b", cts.Token);

        var host = await mesh.ConnectAsync("node-a", "host", "_INBOX_host");
        var body = new Body
        {
            Kind = "assistant.note",
            Lane = "main",
            Destination = new Destination { Mailbox = MailboxB },
            Payload = new AssistantNote { Text = "sealed" }.ToByteString(),
        };
        var reply = Proto.SendResult.Parser.ParseFrom((await host.RequestAsync<byte[], byte[]>("local.v1.out.scope-a.assistant.note", body.ToByteArray())).Data);
        Assert.Equal(Proto.SendState.Queued, reply.State);

        var consumer = await LocalInConsumer.CreateAsync(new NatsJSContext(await mesh.ConnectAsync("node-b", "host", "_INBOX_host")), new ConsumerConfig("host") { AckPolicy = ConsumerConfigAckPolicy.Explicit }, cts.Token);
        Body? delivered = null;
        string? signer = null;
        for (var i = 0; i < 20 && delivered is null; i++)
        {
            await foreach (var msg in consumer.FetchAsync(new NatsJSFetchOpts { MaxMsgs = 1, Expires = TimeSpan.FromSeconds(1) }, NatsRawSerializer<byte[]>.Default, cts.Token))
            {
                delivered = Body.Parser.ParseFrom(msg.Data);
                signer = msg.Headers?[LocalInDelivery.SignerKeyIdHeader].ToString();
                await msg.AckAsync(cancellationToken: cts.Token);
            }
        }

        Assert.Equal(("node-a", "sealed"), (delivered!.Node, AssistantNote.Parser.ParseFrom(delivered.Payload).Text));
        Assert.Equal(scope.IdentityOf("node-a").ToString(), signer);

        // What the hub stored is the sealed envelope: the text is not in it.
        var hubJs = new NatsJSContext(await mesh.ConnectAsync("node-b", "scope", "_INBOX_" + MailboxB), new NatsJSOpts(NatsOpts.Default, domain: "hub-h1"));
        var mail = await hubJs.GetStreamAsync("MAIL");
        var stored = await mail.GetAsync(new StreamMsgGetRequest { LastBySubj = "scope-a.node." + MailboxB + ".in" });
        Assert.DoesNotContain("sealed", System.Text.Encoding.UTF8.GetString(stored.Message.Data.Span), StringComparison.Ordinal);

        for (var i = 0; i < 100 && (await a.Outbox.StatusAsync()).Total > 0; i++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(0, (await a.Outbox.StatusAsync()).Total);
        await cts.CancelAsync();
    }

    private static async Task<AgentRuntime> StartAgentAsync(MeshTopology mesh, RealScope scope, string node, CancellationToken ct)
    {
        var rosters = scope.RostersOf(node, TimeProvider.System);
        var connections = new AgentConnections(
            await mesh.ConnectAsync(node, "agentstate"),
            await mesh.ConnectAsync(node, "agent"),
            new Dictionary<string, INatsConnection> { [RealScope.Scope] = await mesh.ConnectAsync(node, "scope", "_INBOX_" + (node == "node-a" ? MailboxA : MailboxB)) });
        var runtime = await AgentRuntime.CreateAsync(connections, rosters, scope.CryptoOf(node, rosters), TimeProvider.System, new AgentRuntimeOptions { Scopes = [RealScope.Scope], PassEvery = TimeSpan.FromMilliseconds(200) }, new StderrAgentLog(), ct);
        _ = Task.Run(() => runtime.RunAsync(ct), ct);
        return runtime;
    }
}
