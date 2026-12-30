using System.Globalization;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Nats;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// The contracts' topology on loopback (3.1, 3.2): hub server "h1" (JetStream domain hub-h1, account scope-a with
/// MAIL and the mailbox consumers a hub service would create) and one node server per node (domain n-&lt;node&gt;,
/// sync_interval always, accounts AGENT, LOCAL and scope-a, scope-a leafed to the hub). Test-only passwords, loopback only.
/// </summary>
internal sealed class MeshTopology : IAsyncDisposable
{
    private readonly List<NatsServerProcess> servers = [];
    private readonly List<NatsConnection> connections = [];

    public NatsServerProcess Hub { get; private set; } = null!;

    public Dictionary<string, NatsServerProcess> Nodes { get; } = [];

    public static async Task<MeshTopology> StartAsync(IReadOnlyDictionary<string, string> mailboxes, params string[] roles)
    {
        var mesh = new MeshTopology();
        try
        {
            var leafPort = NatsServerProcess.FreePort();
            mesh.Hub = await NatsServerProcess.StartAsync("hub-h1", (dir, port) => HubConfig(dir, port, leafPort));
            mesh.servers.Add(mesh.Hub);
            await mesh.CreateMailAsync(mailboxes.Values, roles);
            foreach (var node in mailboxes.Keys)
            {
                var server = await NatsServerProcess.StartAsync(node, (dir, port) => NodeConfig(node, dir, port, leafPort));
                mesh.servers.Add(server);
                mesh.Nodes[node] = server;
                await mesh.WaitForLeafAsync(node);
            }

            return mesh;
        }
        catch
        {
            // A failed start must not leave servers running.
            await mesh.DisposeAsync();
            throw;
        }
    }

    /// <summary>A connection to a node server as user ("agentstate" in AGENT, "agent" or "host" in LOCAL, "scope" in scope-a).</summary>
    public async Task<NatsConnection> ConnectAsync(string node, string user, string? inboxPrefix = null)
    {
        var opts = new NatsOpts
        {
            Url = Nodes[node].Url,
            AuthOpts = new NatsAuthOpts { Username = user, Password = user },
            SerializerRegistry = RawRegistry.Instance,
            InboxPrefix = inboxPrefix ?? "_INBOX",
            Name = node + "-" + user,
        };
        var connection = new NatsConnection(opts);
        await connection.ConnectAsync();
        connections.Add(connection);
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in connections)
        {
            await connection.DisposeAsync();
        }

        foreach (var server in servers.AsEnumerable().Reverse())
        {
            server.Dispose();
        }
    }

    private static string HubConfig(string dir, int port, int leafPort) => string.Create(CultureInfo.InvariantCulture, $$"""
        server_name: "h1"
        listen: "127.0.0.1:{{port}}"
        jetstream { store_dir: "{{dir}}/js", domain: "hub-h1" }
        accounts { scope-a { jetstream: enabled, users: [ { user: "hubsvc", password: "hubsvc" } ] } }
        leafnodes { listen: "127.0.0.1:{{leafPort}}", authorization { user: "leaf", password: "leaf", account: "scope-a" } }
        ping_interval: "5s"
        ping_max: 2
        """);

    private static string NodeConfig(string node, string dir, int port, int leafPort) => string.Create(CultureInfo.InvariantCulture, $$"""
        server_name: "{{node}}"
        listen: "127.0.0.1:{{port}}"
        jetstream { store_dir: "{{dir}}/js", domain: "n-{{node}}", sync_interval: "always" }
        accounts {
          AGENT { jetstream: enabled, users: [ { user: "agentstate", password: "agentstate" } ] }
          LOCAL { jetstream: enabled, users: [ { user: "agent", password: "agent" }, { user: "host", password: "host" }, { user: "hub", password: "hub" } ] }
          scope-a { users: [ { user: "scope", password: "scope" } ] }
        }
        leafnodes { remotes: [ { urls: ["nats-leaf://leaf:leaf@127.0.0.1:{{leafPort}}"], account: "scope-a" } ] }
        ping_interval: "5s"
        ping_max: 2
        """);

    // What the hub service does (step 5): MAIL and one consumer per mailbox and per role.
    private async Task CreateMailAsync(IEnumerable<string> mailboxes, IEnumerable<string> roles)
    {
        await using var hubsvc = new NatsConnection(new NatsOpts
        {
            Url = Hub.Url,
            AuthOpts = new NatsAuthOpts { Username = "hubsvc", Password = "hubsvc" },
            SerializerRegistry = RawRegistry.Instance,
        });
        var js = new NatsJSContext(hubsvc);
        await js.CreateOrUpdateStreamAsync(new StreamConfig("MAIL", ["scope-a.node.*.in", "scope-a.role.*.in"])
        {
            Storage = StreamConfigStorage.File,
            MaxAge = TimeSpan.FromDays(7),
            DuplicateWindow = TimeSpan.FromMinutes(15),
        });
        foreach (var (name, subject) in mailboxes.Select(m => ("mb-" + m, "node." + m)).Concat(roles.Select(r => ("role-" + r, "role." + r))))
        {
            await js.CreateOrUpdateConsumerAsync("MAIL", new ConsumerConfig(name)
            {
                FilterSubject = "scope-a." + subject + ".in",
                AckPolicy = ConsumerConfigAckPolicy.Explicit,
                AckWait = TimeSpan.FromSeconds(60),
                MaxAckPending = 1000,
            });
        }
    }

    // The leaf is up when the hub's JetStream answers through it.
    private async Task WaitForLeafAsync(string node)
    {
        var scope = await ConnectAsync(node, "scope");
        var js = new NatsJSContext(scope, new NatsJSOpts(scope.Opts, domain: "hub-h1"));
        for (var i = 0; i < 100; i++)
        {
            try
            {
                await js.GetStreamAsync("MAIL");
                return;
            }
            catch (Exception e) when (e is NatsException or TimeoutException)
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException(node + ": leaf to the hub did not come up");
    }
}
