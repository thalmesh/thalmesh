using System.Globalization;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Independent hubs h1..hN, each with its own MAIL and mailbox consumers, and node servers rendered by
/// <see cref="NodeConfigRenderer"/>, each leafed to the hubs in order with its own nkey. Stops everything it started.
/// </summary>
internal sealed class RenderedMesh : IAsyncDisposable
{
    private readonly List<NatsServerProcess> owned = [];
    private readonly List<NatsConnection> connections = [];

    public List<NatsServerProcess> Hubs { get; } = [];

    public Dictionary<string, RenderedMeshNode> Nodes { get; } = [];

    public static async Task<RenderedMesh> StartAsync(int hubs, IReadOnlyDictionary<string, string> mailboxes)
    {
        var mesh = new RenderedMesh();
        try
        {
            var leafKeys = mailboxes.Keys.ToDictionary(n => n, _ => TestNodeSettings.NewUser());
            var leafPorts = new List<int>();
            for (var i = 1; i <= hubs; i++)
            {
                var leafPort = NatsServerProcess.FreePort();
                leafPorts.Add(leafPort);
                var hub = await NatsServerProcess.StartAsync("h" + i, (dir, port) => HubConfig(i, dir, port, leafPort, leafKeys.Values.Select(k => k.Public)));
                mesh.owned.Add(hub);
                mesh.Hubs.Add(hub);
                await CreateMailAsync(hub, mailboxes.Values);
            }

            foreach (var (node, mailbox) in mailboxes)
            {
                mesh.Nodes[node] = await mesh.StartNodeAsync(node, mailbox, leafKeys[node].Seed, leafPorts);
            }

            return mesh;
        }
        catch
        {
            await mesh.DisposeAsync();
            throw;
        }
    }

    public async Task<NatsConnection> ConnectAsync(string node, (string Seed, string Public) user, string inboxPrefix = "_INBOX")
    {
        var connection = new NatsConnection(NatsOpts.Default with
        {
            Url = Nodes[node].Server.Url,
            AuthOpts = NatsAuthOpts.Default with { NKey = user.Public, Seed = user.Seed },
            InboxPrefix = inboxPrefix,
            SerializerRegistry = RawRegistry.Instance,
            RequestTimeout = TimeSpan.FromSeconds(3),
        });
        await connection.ConnectAsync();
        connections.Add(connection);
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        // After a test that failed while a server was frozen, closing a connection to it would never end.
        owned.ForEach(s => s.Resume());
        foreach (var connection in connections)
        {
            await connection.DisposeAsync();
        }

        foreach (var server in owned.AsEnumerable().Reverse())
        {
            server.Dispose();
        }
    }

    private async Task<RenderedMeshNode> StartNodeAsync(string node, string mailbox, string leafSeed, List<int> leafPorts)
    {
        var users = new NodeUsers(TestNodeSettings.NewUser(), TestNodeSettings.NewUser(), TestNodeSettings.NewUser(), TestNodeSettings.NewUser());
        var dir = NatsServerProcess.NewDir(node);
        var port = NatsServerProcess.FreePort();
        var urls = leafPorts.Select(p => "nats-leaf://127.0.0.1:" + p.ToString(CultureInfo.InvariantCulture)).ToList();
        var settings = TestNodeSettings.Create(dir, "127.0.0.1:" + port, "127.0.0.1:" + NatsServerProcess.FreePort(), [new NodeScopeLink("scope-a", users.Scope.Public, urls, leafSeed)], new LocalClientUser("host", users.Host.Public, []))
            with { Node = node, AgentNKey = users.Agent.Public, AgentStateNKey = users.AgentState.Public };
        var config = new NodeConfigFile(Path.Combine(dir, "server.conf"), settings);
        await config.WriteAsync();
        var server = await NatsServerProcess.StartFileAsync(dir, port, config.Path);
        owned.Add(server);
        return new RenderedMeshNode(mailbox, config, server, users);
    }

    private static async Task CreateMailAsync(NatsServerProcess hub, IEnumerable<string> mailboxes)
    {
        await using var hubsvc = new NatsConnection(NatsOpts.Default with { Url = hub.Url, AuthOpts = NatsAuthOpts.Default with { Username = "hubsvc", Password = "hubsvc" } });
        var js = new NatsJSContext(hubsvc);
        await js.CreateOrUpdateStreamAsync(new StreamConfig("MAIL", ["scope-a.node.*.in", "scope-a.role.*.in"]) { Storage = StreamConfigStorage.File, DuplicateWindow = TimeSpan.FromMinutes(15) });
        foreach (var mailbox in mailboxes)
        {
            await js.CreateOrUpdateConsumerAsync("MAIL", new ConsumerConfig("mb-" + mailbox)
            {
                FilterSubject = "scope-a.node." + mailbox + ".in",
                AckPolicy = ConsumerConfigAckPolicy.Explicit,
                AckWait = TimeSpan.FromSeconds(60),
            });
        }
    }

    private static string HubConfig(int i, string dir, int port, int leafPort, IEnumerable<string> leafKeys) => string.Create(CultureInfo.InvariantCulture, $$"""
        server_name: "h{{i}}"
        listen: "127.0.0.1:{{port}}"
        jetstream { store_dir: "{{dir}}/js", domain: "hub-h{{i}}" }
        accounts { scope-a { jetstream: enabled, users: [ { user: "hubsvc", password: "hubsvc" }{{string.Concat(leafKeys.Select(k => ", { nkey: \"" + k + "\", allowed_connection_types: [\"LEAFNODE\"] }"))}} ] } }
        leafnodes { listen: "127.0.0.1:{{leafPort}}" }
        ping_interval: "1s"
        ping_max: 2
        """);
}
