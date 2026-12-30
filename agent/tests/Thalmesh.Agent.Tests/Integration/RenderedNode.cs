using System.Globalization;
using NATS.Client.Core;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// One node server started from <see cref="NodeConfigRenderer"/> output, with hub servers h1..hN (independent, each
/// with domain hub-hN and the node's leaf nkey as a LEAFNODE-only user of account scope-a).
/// </summary>
internal sealed class RenderedNode : IAsyncDisposable
{
    private RenderedNode(NodeConfigFile config, NatsServerProcess server, List<NatsServerProcess> hubs, List<int> leafPorts, (string Seed, string Public) agent, (string Seed, string Public) agentState, (string Seed, string Public) host)
    {
        Config = config;
        Server = server;
        Hubs = hubs;
        LeafPorts = leafPorts;
        Agent = agent;
        AgentState = agentState;
        Host = host;
    }

    public NodeConfigFile Config { get; }

    public NatsServerProcess Server { get; }

    public List<NatsServerProcess> Hubs { get; }

    public List<int> LeafPorts { get; }

    public (string Seed, string Public) Agent { get; }

    public (string Seed, string Public) AgentState { get; }

    public (string Seed, string Public) Host { get; }

    public (string Seed, string Public) Hub { get; private init; }

    /// <summary>Starts hubs h1..hN and the node; refuseOnFirst makes h1 accept TCP but refuse the node's leaf nkey.</summary>
    public static async Task<RenderedNode> StartAsync(int hubs, bool refuseOnFirst = false, IReadOnlyList<RoleGrant>? hostRoles = null)
    {
        var leaf = TestNodeSettings.NewUser();
        var hubServers = new List<NatsServerProcess>();
        var leafPorts = new List<int>();
        for (var i = 1; i <= hubs; i++)
        {
            var leafPort = NatsServerProcess.FreePort();
            leafPorts.Add(leafPort);
            hubServers.Add(await NatsServerProcess.StartAsync("h" + i, (dir, port) => HubConfig(i, dir, port, leafPort, refuseOnFirst && i == 1 ? TestNodeSettings.NewUser().Public : leaf.Public)));
        }

        var agent = TestNodeSettings.NewUser();
        var agentState = TestNodeSettings.NewUser();
        var host = TestNodeSettings.NewUser();
        var hub = TestNodeSettings.NewUser();
        var nodeDir = NatsServerProcess.NewDir("node-a");
        var nodePort = NatsServerProcess.FreePort();
        var scope = new NodeScopeLink("scope-a", TestNodeSettings.NewUser().Public, [.. leafPorts.Select(p => "nats-leaf://127.0.0.1:" + p.ToString(CultureInfo.InvariantCulture))], leaf.Seed);
        var settings = TestNodeSettings.Create(nodeDir, "127.0.0.1:" + nodePort, "127.0.0.1:" + NatsServerProcess.FreePort(), [scope], new LocalClientUser("host", host.Public, ["host-inbox"], hostRoles), new LocalClientUser("hub", hub.Public, []))
            with { AgentNKey = agent.Public, AgentStateNKey = agentState.Public };
        var config = new NodeConfigFile(Path.Combine(nodeDir, "server.conf"), settings);
        await config.WriteAsync();
        var server = await NatsServerProcess.StartFileAsync(nodeDir, nodePort, config.Path);
        return new RenderedNode(config, server, hubServers, leafPorts, agent, agentState, host) { Hub = hub };
    }

    public async Task<NatsConnection> ConnectAsync((string Seed, string Public) user, string inboxPrefix = "_INBOX")
    {
        var connection = new NatsConnection(NatsOpts.Default with
        {
            Url = Server.Url,
            AuthOpts = NatsAuthOpts.Default with { NKey = user.Public, Seed = user.Seed },
            InboxPrefix = inboxPrefix,
            SerializerRegistry = RawRegistry.Instance,
            RequestTimeout = TimeSpan.FromSeconds(3),
        });
        await connection.ConnectAsync();
        return connection;
    }

    public ValueTask DisposeAsync()
    {
        Server.Dispose();
        foreach (var hub in Hubs)
        {
            hub.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private static string HubConfig(int i, string dir, int port, int leafPort, string leafNKey) => string.Create(CultureInfo.InvariantCulture, $$"""
        server_name: "h{{i}}"
        listen: "127.0.0.1:{{port}}"
        jetstream { store_dir: "{{dir}}/js", domain: "hub-h{{i}}" }
        accounts { scope-a { jetstream: enabled, users: [ { nkey: "{{leafNKey}}", allowed_connection_types: ["LEAFNODE"] } ] } }
        leafnodes { listen: "127.0.0.1:{{leafPort}}" }
        ping_interval: "1s"
        ping_max: 2
        """);
}
