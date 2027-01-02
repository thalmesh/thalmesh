using System.Globalization;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Host;

/// <summary>
/// Connects the agent to its node server, loads its roster copies and identity, builds the runtime with fail-back,
/// roster sync and epoch rotation, and runs it until stopped.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public static class AgentHost
{
    /// <summary>Runs the agent; returns the process exit code.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static Task<int> RunAsync(AgentConfig config, CancellationToken ct) => RunAsync(config, Console.Error, ct);

    /// <summary>As the public one, with the place its own lines go to.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static async Task<int> RunAsync(AgentConfig config, TextWriter output, CancellationToken ct)
    {
        if (IdentityBinding.Roots(config, out var why) is not { } roots || !KeysPresent(config, out why))
        {
            await output.WriteLineAsync("thalmesh-agent: no identity for this node (" + why + "); not starting.");
            return 3;
        }

        // Every connection opened is closed again when the start fails or the agent stops.
        var opened = new List<NatsConnection>();
        try
        {
            var runtime = await StopDuringStart.RunAsync(
                async () => await BuildAsync(config, roots, await ConnectAllAsync(config, opened, ct), ct),
                ct,
                output);
            if (runtime is null)
            {
                return 0;
            }

            await runtime.RunAsync(ct);
            return 0;
        }
        finally
        {
            foreach (var connection in opened)
            {
                await connection.DisposeAsync();
            }
        }
    }

    private static async Task<AgentRuntime> BuildAsync(AgentConfig config, IReadOnlyDictionary<string, Thalmesh.Identity.Roster.RootKey> roots, AgentConnections connections, CancellationToken ct)
    {
        // Rendered once here, so a bad client or role in the config ends the start instead of the fail-back loop.
        var settings = ConfigLoader.ToNodeSettings(config);
        NodeConfigRenderer.Render(settings);
        var log = new StderrAgentLog();
        var copy = await LoadRosterCopyAsync(config, roots, connections.Agent, log, ct);
        var book = new LeaseBook(await NodeStorage.OpenLeasesAsync(new NatsJSContext(connections.Agent), ct), TimeProvider.System, log.Refused);
        var id = IdentityBinding.TryCreate(config, copy, TimeProvider.System, out var why, book.HolderOf)
            ?? throw new InvalidDataException("no identity for this node: " + why);
        var runtime = await AgentRuntime.CreateAsync(
            connections,
            id.Rosters,
            id.Crypto,
            TimeProvider.System,
            new AgentRuntimeOptions { Scopes = [.. config.Scopes.Select(s => s.Scope)] },
            log,
            ct);
        var nodeIds = config.Scopes.ToDictionary(s => s.Scope, _ => config.Node, StringComparer.Ordinal);
        runtime.AddLocalHandler(new LeaseSignService(id.Rosters, id.Keys, nodeIds, TimeProvider.System).Handler);
        foreach (var scope in config.Scopes)
        {
            IdentityLoops.Attach(runtime, scope.Scope, config.Node, connections.Scopes[scope.Scope], copy, id.Rosters, id.Keys[scope.Scope], TimeProvider.System);
        }

        var reloader = new SignalReloader(settings.PidFile);
        var monitor = new FailBackMonitor(
            new NodeConfigFile(config.Under("server", "server.conf"), settings),
            new MonitorLeafStatus(new HttpClient { Timeout = TimeSpan.FromSeconds(2) }, settings.Monitor),
            new TcpHubProbe(TimeSpan.FromSeconds(2)),
            reloader,
            TimeProvider.System,
            runtime.OnHubChanged,
            warn: log.Refused,
            linkBack: runtime.OnLinkBack);
        runtime.Attach(monitor);
        var grants = settings.Clients.SelectMany(c => c.Roles ?? []);
        var inForce = new ConfigInForce(new HttpClient { Timeout = TimeSpan.FromSeconds(2) }, settings, reloader, TimeProvider.System, log.Refused);
        await RoleLeaseBinding.AttachAsync(runtime, config.Node, connections.Scopes, id, book, grants, inForce.WaitAsync, TimeProvider.System, ct);
        return runtime;
    }

    private static async Task<AgentConnections> ConnectAllAsync(AgentConfig config, List<NatsConnection> opened, CancellationToken ct)
    {
        var url = "nats://" + config.Listen;
        async Task<NatsConnection> Open(string what, string seed, string inbox)
        {
            var connection = await ConnectAsync(url, what, seed, inbox, ct);
            opened.Add(connection);
            return connection;
        }

        // The node server is a service of its own and may still be starting: wait for it instead of exiting.
        var agent = await ConnectRetry.UntilConnectedAsync(
            _ => Open("AGENT", ConfigLoader.AgentStateSeedFile(config), "_INBOX_agent"),
            e => e is NatsException,
            TimeProvider.System,
            (e, wait) => Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"thalmesh-agent: node server at {url} not reachable ({e.Message}), retry in {wait.TotalSeconds:0} s")),
            ct);
        var local = await Open("LOCAL", ConfigLoader.AgentSeedFile(config), "_INBOX_agent");
        var scopes = new Dictionary<string, INatsConnection>();
        foreach (var scope in config.Scopes)
        {
            scopes[scope.Scope] = await Open(scope.Scope, ConfigLoader.ScopeSeedFile(config, scope), "_INBOX_" + scope.Mailbox);
        }

        return new AgentConnections(agent, local, scopes);
    }

    // The roster copies in AGENT, seeded at the first start from the join step's snapshot (roster/<scope>.records).
    private static async Task<RosterCopy> LoadRosterCopyAsync(AgentConfig config, IReadOnlyDictionary<string, Thalmesh.Identity.Roster.RootKey> roots, INatsConnection agent, StderrAgentLog log, CancellationToken ct)
    {
        var js = new NatsJSContext(agent);
        var buckets = new Dictionary<string, IKvBucket>(StringComparer.Ordinal);
        foreach (var scope in config.Scopes)
        {
            buckets[scope.Scope] = await NodeStorage.OpenRosterAsync(js, scope.Scope, ct);
        }

        var copy = new RosterCopy(roots, buckets, TimeProvider.System, log.Refused);
        await copy.LoadAsync(ct);
        var snapshot = new FileRosterSource(config.StateDir);
        foreach (var scope in config.Scopes)
        {
            await copy.OfferAsync(scope.Scope, snapshot.Records(scope.Scope), ct);
        }

        return copy;
    }

    private static bool KeysPresent(AgentConfig config, out string why)
    {
        var missing = config.Scopes.Select(s => config.Under("keys", s.Scope, "identity.key")).FirstOrDefault(f => !File.Exists(f));
        why = missing is null ? string.Empty : "no " + missing;
        return missing is null;
    }

    private static async Task<NatsConnection> ConnectAsync(string url, string what, string seedFile, string inboxPrefix, CancellationToken ct)
    {
        var connection = LastingConnection.Create(NatsOpts.Default with
        {
            Url = url,
            AuthOpts = NatsAuthOpts.Default with { NKey = ConfigLoader.PublicOf(seedFile), Seed = ConfigLoader.ReadSeed(seedFile) },
            InboxPrefix = inboxPrefix,
            SerializerRegistry = RawRegistry.Instance,
        }, "node server, " + what, new StderrAgentLog().Info);
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
