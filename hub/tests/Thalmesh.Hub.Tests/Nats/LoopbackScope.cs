using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Tests.Nats;

/// <summary>
/// One scope on loopback: a hub server rendered from the roster, plus node servers that link to it as leaves the way
/// the contract describes (hand-written here; the node server config belongs to the node agent). Everything lives
/// in a temp directory and is killed on dispose.
/// </summary>
internal sealed class LoopbackScope : IAsyncDisposable
{
    public const string Scope = "scope-t";
    public const string HubNode = "hub-p";

    private readonly List<IAsyncDisposable> owned = [];
    private readonly HttpClient http = new();
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("thalmesh-hub-");

    private LoopbackScope(string bin)
    {
        Bin = bin;
    }

    public string Bin { get; }

    private string LeafScheme => Ca is null ? "nats-leaf" : "tls";

    private string LeafTls => Ca is null ? "" : ", tls: { ca_file: \"" + Ca.CaFile + "\" }";

    /// <summary>The CA of the hub's TLS listeners, when they are on TLS.</summary>
    public TestCa? Ca { get; private init; }

    public Dictionary<string, TestKey> Keys { get; } = [];

    public Dictionary<string, string> Mailboxes { get; } = [];

    public RosterSnapshot Roster { get; set; } = new() { Scope = Scope };

    public HubSettings Settings { get; private set; } = null!;

    public TestKey ServiceKey { get; } = TestKey.Create();

    public TestKey StateKey { get; } = TestKey.Create();

    public TestKey SystemKey { get; } = TestKey.Create();

    /// <summary>The hub service's system-account connection (leaf kicks).</summary>
    public NatsConnection System { get; private set; } = null!;

    /// <summary>The hub service's connection to the hub-only account (ROSTER, LEASE).</summary>
    public NatsConnection State { get; private set; } = null!;

    public NatsServerProcess Hub { get; private set; } = null!;

    public NatsConnection Service { get; private set; } = null!;

    public MailStore Mail { get; private set; } = null!;

    public string HubConfPath => Path.Combine(dir.FullName, "hub.conf");

    public string WebSocketUrl => (Settings.Tls is null ? "ws://" : "wss://") + Settings.WebSocket!.Listen;

    public static string Domain => HubConfigRenderer.Domain(HubNode);

    /// <summary>Like <see cref="StartAsync"/>, but a missing nats-server fails the test instead of skipping it.</summary>
    public static Task<LoopbackScope> RequireAsync(params (string Id, string Kind, string[] Roles)[] nodes) =>
        RequireAsync(null, nodes);

    /// <summary>As above, with the hub's leaf and WebSocket listeners on TLS when tls is given.</summary>
    public static async Task<LoopbackScope> RequireAsync(TestCa? tls, params (string Id, string Kind, string[] Roles)[] nodes) =>
        await StartAsync(tls, nodes) ?? throw new InvalidOperationException(
            "nats-server not found: run hub/scripts/fetch-tools.sh (these tests never skip)");

    /// <summary>Starts the hub for the hub node plus the given (id, kind, roles) nodes; null when no nats-server.</summary>
    public static Task<LoopbackScope?> StartAsync(params (string Id, string Kind, string[] Roles)[] nodes) =>
        StartAsync(null, nodes);

    private static async Task<LoopbackScope?> StartAsync(TestCa? tls, (string Id, string Kind, string[] Roles)[] nodes)
    {
        var bin = TestData.NatsServer();
        if (bin is null)
        {
            return null;
        }

        var s = new LoopbackScope(bin) { Ca = tls };
        var all = nodes.Prepend((HubNode, DeviceKind.Node, ["hub"])).ToList();
        var views = all.Select(n => s.AddNode(n.Item1, n.Item2, n.Item3)).ToList();
        s.Roster = new RosterSnapshot { Scope = Scope, Nodes = views, Hubs = [HubNode] };
        s.Settings = new HubSettings
        {
            ServerName = "loop-hub",
            PingInterval = "1s",
            Listen = NatsServerProcess.FreeAddress(),
            Monitor = NatsServerProcess.FreeAddress(),
            LeafListen = NatsServerProcess.FreeAddress(),
            LeafAdvertise = "127.0.0.1:1", // replaced below once the port is known
            WebSocket = new WebSocketSettings { Listen = NatsServerProcess.FreeAddress() },
            StoreDir = Path.Combine(s.dir.FullName, "hub-js"),
            SystemUser = s.SystemKey.Public,
            Tls = tls?.Tls,
            Scopes = [new ScopeSettings { Scope = Scope, Node = HubNode, ServiceUser = s.ServiceKey.Public, StateUser = s.StateKey.Public }],
        };
        s.Settings = s.Settings with { LeafAdvertise = s.Settings.LeafListen };
        await File.WriteAllTextAsync(s.HubConfPath, s.Render());
        s.Hub = await NatsServerProcess.StartAsync(bin, s.HubConfPath, s.Settings.Listen);
        s.owned.Add(s.Hub);
        s.Service = s.Own(new NatsConnection(s.ServiceKey.Opts("nats://" + s.Settings.Listen, Thalmesh.Hub.Service.HubScope.ServiceInboxPrefix)));
        s.State = s.Own(new NatsConnection(s.StateKey.Opts("nats://" + s.Settings.Listen)));
        s.System = s.Own(new NatsConnection(s.SystemKey.Opts("nats://" + s.Settings.Listen, AccountWriter.SystemInboxPrefix)));
        s.Mail = new MailStore(new NatsJSContext(s.Service), Scope);
        try
        {
            await HubBuckets.EnsureAsync(new NatsJSContext(s.Service), new NatsJSContext(s.State), Scope);
            foreach (var v in views)
            {
                await s.Mail.EnsureMailboxConsumerAsync(v.Mailbox);
            }
        }
        catch
        {
            await s.DisposeAsync(); // a failed start leaves no nats-server behind
            throw;
        }

        return s;
    }

    public string Render() => HubConfigRenderer.Render([Roster], Settings);

    /// <summary>Starts a node's own server with LOCAL and the scope account, its leaf on the hub; returns its URL.</summary>
    public async Task<(string Url, TestKey Agent)> StartNodeServerAsync(string node)
    {
        var agent = TestKey.Create();
        var listen = NatsServerProcess.FreeAddress();
        var conf = $$"""
            server_name: "node-{{node}}"
            listen: "{{listen}}"
            ping_interval: "1s"
            ping_max: 2
            jetstream { store_dir: "{{Path.Combine(dir.FullName, "js-" + node)}}", domain: "n-{{node}}", sync_interval: "always" }
            accounts {
              LOCAL { jetstream: enabled, users: [ { nkey: "{{TestKey.Create().Public}}" } ] }
              "{{Scope}}" { users: [ { nkey: "{{agent.Public}}" } ] }
            }
            leafnodes {
              reconnect: "1s"
              remotes: [ { urls: ["{{LeafScheme}}://{{Settings.LeafListen}}"], account: "{{Scope}}", nkey: "{{Keys[node].Seed}}"{{LeafTls}} } ]
            }
            """;
        var path = Path.Combine(dir.FullName, $"node-{node}.conf");
        await File.WriteAllTextAsync(path, conf);
        owned.Add(await NatsServerProcess.StartAsync(Bin, path, listen));
        return ("nats://" + listen, agent);
    }

    /// <summary>Connects the node agent to its own server in the scope account with the node's reply prefix.</summary>
    public async Task<NatsConnection> ConnectAgentAsync(string url, TestKey agent, string node)
    {
        var c = Own(new NatsConnection(agent.Opts(url, MailNames.InboxPrefix(Mailboxes[node]))));
        await c.ConnectAsync();
        return c;
    }

    /// <summary>Connects straight to the hub as a roster user (apps over WebSocket, or a test client).</summary>
    public async Task<NatsConnection> ConnectAsUserAsync(string node, string url)
    {
        var c = Own(new NatsConnection(PinCa(Keys[node].Opts(url, MailNames.InboxPrefix(Mailboxes[node])))));
        await c.ConnectAsync();
        return c;
    }

    /// <summary>With TLS on, client options that trust the hub's test CA (pinned) over WebSocket.</summary>
    public NatsOpts PinCa(NatsOpts o)
    {
        if (Ca is null)
        {
            return o;
        }

        System.Net.Security.RemoteCertificateValidationCallback validate = new Thalmesh.Hub.Lease.PinnedCa(Ca.CaFile).Validate;
        return o with
        {
            WebSocketOpts = new NatsWebSocketOpts
            {
                ConfigureClientWebSocketOptions = (_, w, _) =>
                {
                    w.RemoteCertificateValidationCallback = validate;
                    return ValueTask.CompletedTask;
                },
            },
        };
    }

    /// <summary>Waits until the hub has (or no longer has) a leaf connection from the named node server.</summary>
    public async Task WaitLeafAsync(string node, bool present = true)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var leafs = "";
        while (DateTime.UtcNow < deadline)
        {
            leafs = await http.GetStringAsync($"http://{Settings.Monitor}/leafz");
            if (leafs.Contains($"\"node-{node}\"", StringComparison.Ordinal) == present)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"leaf of {node} present={!present} after 10 s: {leafs}\n{Hub.Log}");
    }

    /// <summary>The names of the hub's current leaf links.</summary>
    public async Task<string> LeafNamesAsync() => await http.GetStringAsync($"http://{Settings.Monitor}/leafz");

    public async ValueTask DisposeAsync()
    {
        for (var i = owned.Count - 1; i >= 0; i--)
        {
            await owned[i].DisposeAsync();
        }

        http.Dispose();
        dir.Delete(true);
    }

    private NodeView AddNode(string id, string kind, string[] roles)
    {
        var key = TestKey.Create();
        Keys[id] = key;
        var mailbox = new string(Enumerable.Range(0, 20).Select(_ => "abcdefghijklmnopqrstuvwxyz234567"[Random.Shared.Next(32)]).ToArray());
        Mailboxes[id] = mailbox;
        return new NodeView { Id = id, Kind = kind, Mailbox = mailbox, NKey = key.Public, Roles = roles };
    }

    private NatsConnection Own(NatsConnection c)
    {
        owned.Add(c);
        return c;
    }
}
