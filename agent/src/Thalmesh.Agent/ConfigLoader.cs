using System.Text.Json;
using NATS.NKeys;
using Thalmesh.Messaging;
using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Host;

/// <summary>Reads the agent's config and turns it into the node server settings. Seeds are read, never printed.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public static class ConfigLoader
{
    /// <summary>
    /// Reads and checks the config file. When it lists no scopes, they come from the scope files that pairing wrote
    /// (&lt;state&gt;/scopes/*.json); each must be for this node.
    /// </summary>
    public static async Task<AgentConfig> LoadAsync(string path, CancellationToken ct = default)
    {
        AgentConfig config;
        await using (var file = File.OpenRead(path))
        {
            config = await JsonSerializer.DeserializeAsync(file, AgentConfigJson.Default.AgentConfig, ct)
                ?? throw new InvalidDataException("empty config");
        }

        var fromFiles = Path.IsPathRooted(config.StateDir) && config.Scopes.Count == 0;
        if (fromFiles)
        {
            config.Scopes = await ScopesFromFilesAsync(config, ct);
            if (config.Scopes.Count == 0)
            {
                throw new NodeNotPairedException();
            }
        }

        if (!Path.IsPathRooted(config.StateDir) || config.Scopes.Count == 0 || config.Scopes.Any(s => s.Hubs.Count != s.HubLeafUrls.Count))
        {
            throw new InvalidDataException("config: state_dir must be absolute, and every scope needs hubs and hub_leaf_urls in the same order");
        }

        if (!fromFiles)
        {
            config.Scopes = [.. config.Scopes.Select(s => s.CaFile is null ? s with { CaFile = CaFromScopeFile(config, s) } : s)];
        }

        return config;
    }

    // For a scope listed in the config without a ca_file: the CA that pairing wrote next to the scope file. The scope
    // file must pass the checks of the scope-files path and carry the config's root key; if not it is ignored.
    private static string? CaFromScopeFile(AgentConfig config, ScopeConfig scope)
    {
        var path = config.Under("scopes", scope.Scope + ".json");
        if (!Subjects.IsValidScope(scope.Scope) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var file = JsonSerializer.Deserialize(PrivateFiles.Read(path), AgentConfigJson.Default.ScopeFile) ?? throw new InvalidDataException("empty " + path);
            CheckScopeFile(path, file, config.Node);
            if (string.IsNullOrEmpty(file.RootPublicKey))
            {
                throw new InvalidDataException(path + " has no root_public_key");
            }

            if (scope.RootPublicKey is not null && !RootKeyBytes(scope.RootPublicKey).AsSpan().SequenceEqual(RootKeyBytes(file.RootPublicKey)))
            {
                throw new InvalidDataException(path + " has another root key than the config");
            }

            return CaPath(path, file.CaFile);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or FormatException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"thalmesh-agent: ignoring scope file {path} for its ca_file: {e.Message}");
            return null;
        }
    }

    // ca_file of a scope file is relative to that file's folder.
    private static string? CaPath(string scopeFile, string? ca) =>
        string.IsNullOrEmpty(ca) ? null : Path.GetFullPath(ca, Path.GetDirectoryName(scopeFile)!);

    /// <summary>A root key from the config or a scope file: hex (as pairing writes it) or base64.</summary>
    public static byte[] RootKeyBytes(string text) =>
        text.Length == 130 && text.All(Uri.IsHexDigit) ? Convert.FromHexString(text) : Convert.FromBase64String(text);

    /// <summary>
    /// Creates the agent's own local nkey seeds (LOCAL, AGENT and per scope) and those of the local clients configured
    /// without an nkey, when they are missing, mode 0600 in folders of mode 0700. They never leave the node; the leaf
    /// seed (keys/&lt;scope&gt;/nats.nk) comes from pairing.
    /// </summary>
    public static void EnsureLocalSeeds(AgentConfig c)
    {
        // First, so a bad client name is refused before any file is written.
        var clients = c.Clients.Where(x => x.NKey is null).Select(x => ClientSeedFile(c, x)).ToList();
        List<string> files = [AgentSeedFile(c), AgentStateSeedFile(c), .. c.Scopes.Select(s => ScopeSeedFile(c, s)), .. clients];
        foreach (var file in files)
        {
            // An empty file (a crash in an older version's write) counts as absent.
            if (File.Exists(file) && new FileInfo(file).Length > 0)
            {
                continue;
            }

            using var pair = KeyPair.CreatePair(PrefixByte.User);
            PrivateFiles.WriteAtomic(file, pair.GetSeed() + "\n");
        }
    }

    // A scope file carries the pinned root key and names paths, a bucket and an inbox prefix: every token is checked.
    private static void CheckScopeFile(string path, ScopeFile scope, string node)
    {
        var ok = Subjects.IsValidScope(scope.Scope)
            && Path.GetFileName(path) == scope.Scope + ".json"
            && Subjects.IsValidMailbox(scope.Mailbox)
            && Tokens.IsValidName(scope.NodeId)
            && scope.Hubs.All(h => Tokens.IsValidName(h.NodeId) && h.HubLeafUrls.Count > 0);
        if (!ok)
        {
            throw new InvalidDataException(path + ": scope, file name, mailbox, node id or hubs are not valid");
        }

        if (scope.NodeId != node)
        {
            throw new InvalidDataException(path + " is for node " + scope.NodeId + ", not " + node);
        }
    }

    private static async Task<List<ScopeConfig>> ScopesFromFilesAsync(AgentConfig config, CancellationToken ct)
    {
        var dir = config.Under("scopes");
        var scopes = new List<ScopeConfig>();
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : [];
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var path in files)
        {
            var scope = JsonSerializer.Deserialize(PrivateFiles.Read(path), AgentConfigJson.Default.ScopeFile) ?? throw new InvalidDataException("empty " + path);
            CheckScopeFile(path, scope, config.Node);

            scopes.Add(new ScopeConfig
            {
                Scope = scope.Scope,
                Mailbox = scope.Mailbox,
                RootPublicKey = scope.RootPublicKey,
                CaFile = CaPath(path, scope.CaFile),
                Hubs = [.. scope.Hubs.Select(h => h.NodeId)],
                HubLeafUrls = [.. scope.Hubs.Select(h => h.HubLeafUrls.FirstOrDefault() ?? string.Empty)],
            });
        }

        return scopes;
    }

    /// <summary>
    /// render-config: creates the missing local seeds, then writes the node server config (mode 0600) to output, by
    /// default &lt;state&gt;/server/server.conf. Returns the path written.
    /// </summary>
    public static async Task<string> WriteServerConfigAsync(AgentConfig config, string? output = null)
    {
        EnsureLocalSeeds(config);
        output ??= ServerConfigFile(config);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await new NodeConfigFile(output, ToNodeSettings(config)).WriteAsync();
        return output;
    }

    /// <summary>The node server config the agent reloads and the server service runs.</summary>
    public static string ServerConfigFile(AgentConfig c) => c.Under("server", "server.conf");

    /// <summary>The node server settings the renderer takes.</summary>
    public static NodeServerSettings ToNodeSettings(AgentConfig c) => new()
    {
        Node = c.Node,
        Listen = c.Listen,
        Monitor = c.Monitor,
        PidFile = c.Under("server", "nats-server.pid"),
        StoreDir = c.Under("server", "js"),
        AgentNKey = PublicOf(AgentSeedFile(c)),
        AgentStateNKey = PublicOf(AgentStateSeedFile(c)),
        Clients = [.. c.Clients.Select(x => new LocalClientUser(x.Name, x.NKey ?? PublicOf(ClientSeedFile(c, x)), x.Durables ?? [], RolesOf(x)))],
        Scopes = [.. c.Scopes.Select(s => new NodeScopeLink(s.Scope, PublicOf(ScopeSeedFile(c, s)), s.HubLeafUrls, ReadSeed(LeafSeedFile(c, s)), s.CaFile))],
    };

    private static List<RoleGrant> RolesOf(ClientConfig client) =>
        [.. (client.Roles ?? []).SelectMany(s => s.Value.Select(role => new RoleGrant(s.Key, role)))];

    /// <summary>The agent's seed file in LOCAL.</summary>
    public static string AgentSeedFile(AgentConfig c) => c.AgentSeedFile ?? c.Under("local", "agent.nk");

    /// <summary>The agent's seed file in AGENT.</summary>
    public static string AgentStateSeedFile(AgentConfig c) => c.AgentStateSeedFile ?? c.Under("agent", "agent.nk");

    /// <summary>
    /// The seed file the agent creates for a local client (contracts 2.1). The name becomes a file name next to the
    /// agent's own seed, so it is checked here, before anything is written.
    /// </summary>
    public static string ClientSeedFile(AgentConfig c, ClientConfig client) =>
        Tokens.IsValidName(client.Name) && client.Name != "agent"
            ? c.Under("local", client.Name + ".nk")
            : throw new InvalidDataException("config: bad client name " + client.Name);

    /// <summary>The agent's seed file in a scope account.</summary>
    public static string ScopeSeedFile(AgentConfig c, ScopeConfig s) => s.AgentSeedFile ?? c.Under("keys", s.Scope, "agent.nk");

    /// <summary>The node's leaf seed file of a scope (contracts 1.2).</summary>
    public static string LeafSeedFile(AgentConfig c, ScopeConfig s) => s.LeafSeedFile ?? c.Under("keys", s.Scope, "nats.nk");

    /// <summary>A seed from its file (first line, trimmed); the file must be readable by its owner only (0600).</summary>
    public static string ReadSeed(string file) =>
        PrivateFiles.Read(file).Split('\n', 2)[0].Trim() is { Length: > 0 } seed ? seed : throw new InvalidDataException("seed file " + file + " is empty");

    /// <summary>The public user key of the seed in a file.</summary>
    public static string PublicOf(string seedFile)
    {
        using var pair = KeyPair.FromSeed(ReadSeed(seedFile));
        return pair.GetPublicKey();
    }
}
