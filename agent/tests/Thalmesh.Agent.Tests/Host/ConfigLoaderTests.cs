using System.Diagnostics;
using Thalmesh.Agent.Host;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Integration;
using Thalmesh.Agent.Tests.Node;

namespace Thalmesh.Agent.Tests.Host;

/// <summary>The agent's config file: defaults under the state folder, checks, and a node config nats-server accepts.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class ConfigLoaderTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-agent-test-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public async Task AConfigWithDefaultKeyPaths_RendersANodeConfigThatNatsServerAccepts()
    {
        var agent = WriteSeed("local", "agent.nk");
        var agentState = WriteSeed("agent", "agent.nk");
        var scopeAgent = WriteSeed("keys/scope-a", "agent.nk");
        var leaf = WriteSeed("keys/scope-a", "nats.nk");
        var host = TestNodeSettings.NewUser();
        var path = Path.Combine(dir, "agent.json");
        await File.WriteAllTextAsync(path, $$"""
            {
              // comments and trailing commas are fine
              "node": "node-a",
              "state_dir": "{{dir}}",
              "clients": [ { "name": "host", "nkey": "{{host.Public}}", "roles": { "scope-a": ["dispatcher"] } } ],
              "scopes": [ { "scope": "scope-a", "mailbox": "mbx0000000000a", "hubs": ["h1", "h2"],
                            "hub_leaf_urls": ["nats-leaf://127.0.0.1:7422", "nats-leaf://127.0.0.1:7423"], } ],
            }
            """);

        var config = await ConfigLoader.LoadAsync(path);
        var settings = ConfigLoader.ToNodeSettings(config);
        Assert.Equal([new RoleGrant("scope-a", "dispatcher")], settings.Clients[0].Roles!);
        Assert.Equal((agent.Public, agentState.Public), (settings.AgentNKey, settings.AgentStateNKey));
        Assert.Equal((scopeAgent.Public, leaf.Seed), (settings.Scopes[0].AgentNKey, settings.Scopes[0].LeafSeed));
        Assert.Equal(Path.Combine(dir, "server", "nats-server.pid"), settings.PidFile);

        var conf = Path.Combine(dir, "server.conf");
        await new NodeConfigFile(conf, settings).WriteAsync();
        var check = Process.Start(new ProcessStartInfo(NatsServerProcess.Binary, ["-t", "-c", conf]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var output = await check.StandardError.ReadToEndAsync() + await check.StandardOutput.ReadToEndAsync();
        await check.WaitForExitAsync();
        Assert.True(check.ExitCode == 0, output);
    }

    [Theory]
    [InlineData("relative state dir", """{ "node": "node-a", "state_dir": "state", "scopes": [ { "scope": "s", "mailbox": "mbx0000000000a", "hubs": ["h1"], "hub_leaf_urls": ["nats-leaf://127.0.0.1:1"] } ] }""")]
    [InlineData("no scopes", """{ "node": "node-a", "state_dir": "/s", "scopes": [] }""")]
    [InlineData("hubs and urls differ", """{ "node": "node-a", "state_dir": "/s", "scopes": [ { "scope": "s", "mailbox": "mbx0000000000a", "hubs": ["h1", "h2"], "hub_leaf_urls": ["nats-leaf://127.0.0.1:1"] } ] }""")]
    public async Task ABadConfig_IsRefused(string what, string json)
    {
        var path = Path.Combine(dir, "bad.json");
        await File.WriteAllTextAsync(path, json);
        await Assert.ThrowsAnyAsync<Exception>(() => ConfigLoader.LoadAsync(path));
        Assert.NotEmpty(what);
    }

    [Fact]
    public async Task ANodeWithoutScopeFiles_IsNotPaired()
    {
        var path = Path.Combine(dir, "agent.json");
        await File.WriteAllTextAsync(path, $$"""{ "node": "node-a", "state_dir": "{{dir}}" }""");

        await Assert.ThrowsAsync<NodeNotPairedException>(() => ConfigLoader.LoadAsync(path));
    }

    [Fact]
    public async Task ScopesComeFromThePairingFiles_WithAHexRootKey()
    {
        var root = Thalmesh.Identity.Keys.IdentityPrivateKey.Generate();
        Directory.CreateDirectory(Path.Combine(dir, "scopes"));
        await File.WriteAllTextAsync(Path.Combine(dir, "scopes", "scope-a.json"), $$"""
            {"scope":"scope-a","root_public_key":"{{Convert.ToHexStringLower(root.PublicKey.ToBytes())}}","node_id":"node-a","kind":"node",
             "mailbox":"mbx0000000000a","nats_user":"U","hubs":[{"node_id":"h1","hub_leaf_urls":["nats-leaf://127.0.0.1:7422","nats-leaf://10.0.0.1:7422"],"app_websocket_urls":[]},
             {"node_id":"h2","hub_leaf_urls":["nats-leaf://127.0.0.1:7423"],"app_websocket_urls":[]}]}
            """);
        Private(Path.Combine(dir, "scopes", "scope-a.json"));
        var path = Path.Combine(dir, "agent.json");
        await File.WriteAllTextAsync(path, $$"""{ "node": "node-a", "state_dir": "{{dir}}" }""");

        var config = await ConfigLoader.LoadAsync(path);
        var scope = Assert.Single(config.Scopes);
        Assert.Equal(("scope-a", "mbx0000000000a"), (scope.Scope, scope.Mailbox));
        Assert.Equal(["h1", "h2"], scope.Hubs);
        Assert.Equal(["nats-leaf://127.0.0.1:7422", "nats-leaf://127.0.0.1:7423"], scope.HubLeafUrls);
        Assert.Equal(root.PublicKey.ToBytes(), ConfigLoader.RootKeyBytes(scope.RootPublicKey!));
        Assert.NotNull(IdentityBinding.Roots(config, out _));
    }

    [Theory]
    [InlineData("scope-a.json", """{"scope":"scope-a","root_public_key":"00","node_id":"node-b","mailbox":"mbx0000000000b","hubs":[]}""", true)]
    [InlineData("scope-b.json", """{"scope":"scope-a","root_public_key":"00","node_id":"node-a","mailbox":"mbx0000000000a","hubs":[]}""", true)]
    [InlineData("x.json", """{"scope":"../x","root_public_key":"00","node_id":"node-a","mailbox":"mbx0000000000a","hubs":[]}""", true)]
    [InlineData("scope-a.json", """{"scope":"scope-a","root_public_key":"00","node_id":"node-a","mailbox":">","hubs":[]}""", true)]
    [InlineData("scope-a.json", """{"scope":"scope-a","root_public_key":"00","node_id":"node-a","mailbox":"mbx0000000000a","hubs":[{"node_id":"h 1","hub_leaf_urls":["nats-leaf://127.0.0.1:1"]}]}""", true)]
    [InlineData("scope-a.json", """{"scope":"scope-a","root_public_key":"00","node_id":"node-a","mailbox":"mbx0000000000a","hubs":[{"node_id":"h1","hub_leaf_urls":["nats-leaf://127.0.0.1:1"]}]}""", false)]
    public async Task ABadOrUnprotectedScopeFile_IsRefused(string name, string json, bool privateMode)
    {
        Directory.CreateDirectory(Path.Combine(dir, "scopes"));
        var file = Path.Combine(dir, "scopes", name);
        await File.WriteAllTextAsync(file, json);
        if (privateMode)
        {
            Private(file);
        }
        else
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }

        var path = Path.Combine(dir, "agent.json");
        await File.WriteAllTextAsync(path, $$"""{ "node": "node-a", "state_dir": "{{dir}}" }""");
        await Assert.ThrowsAsync<InvalidDataException>(() => ConfigLoader.LoadAsync(path));
    }

    [Fact]
    public void ASymlinkedSeed_IsRefused()
    {
        var target = WriteSeed("keys/scope-a", "real.nk");
        var link = Path.Combine(dir, "keys/scope-a", "nats.nk");
        File.CreateSymbolicLink(link, Path.Combine(dir, "keys/scope-a", "real.nk"));
        Assert.Throws<InvalidDataException>(() => ConfigLoader.ReadSeed(link));
        Assert.NotNull(target.Seed);
    }

    [Fact]
    public void ASeedInAFolderOthersMayWrite_IsRefused()
    {
        WriteSeed("open", "nats.nk");
        File.SetUnixFileMode(Path.Combine(dir, "open"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        Assert.Throws<InvalidDataException>(() => ConfigLoader.ReadSeed(Path.Combine(dir, "open", "nats.nk")));
    }

    [Fact]
    public void AnEmptySeedLeftByACrash_IsCreatedAgain()
    {
        var config = new AgentConfig { Node = "node-a", StateDir = dir, Scopes = [] };
        var file = ConfigLoader.AgentSeedFile(config);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Empty);
        ConfigLoader.EnsureLocalSeeds(config);
        Assert.StartsWith("SU", ConfigLoader.ReadSeed(file), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }

    private static void Private(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

    [Fact]
    public void LocalSeeds_AreCreatedOwnerOnlyAndKept()
    {
        var config = new AgentConfig { Node = "node-a", StateDir = dir, Scopes = [new ScopeConfig { Scope = "scope-a", Mailbox = "mbx0000000000a", Hubs = [], HubLeafUrls = [] }] };
        ConfigLoader.EnsureLocalSeeds(config);
        var files = new[] { ConfigLoader.AgentSeedFile(config), ConfigLoader.AgentStateSeedFile(config), ConfigLoader.ScopeSeedFile(config, config.Scopes[0]) };
        var publics = files.Select(ConfigLoader.PublicOf).ToList();
        Assert.Equal(3, publics.Distinct().Count());
        Assert.All(files, f => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f)));

        ConfigLoader.EnsureLocalSeeds(config);
        Assert.Equal(publics, files.Select(ConfigLoader.PublicOf));
    }

    [Fact]
    public void AClientWithoutAnNKey_GetsItsSeedFromTheAgent_OneWithAnNKeyDoesNot()
    {
        var own = TestNodeSettings.NewUser().Public;
        var config = new AgentConfig { Node = "node-a", StateDir = dir, Clients = [new ClientConfig("host", Durables: ["host-in-scope-a"]), new ClientConfig("tool", own)] };
        ConfigLoader.EnsureLocalSeeds(config);
        var file = Path.Combine(dir, "local", "host.nk");
        var created = ConfigLoader.PublicOf(file);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.False(File.Exists(Path.Combine(dir, "local", "tool.nk")));

        ConfigLoader.EnsureLocalSeeds(config);
        var clients = ConfigLoader.ToNodeSettings(config).Clients;
        Assert.Equal([created, own], clients.Select(c => c.NKey));
        Assert.Equal(["host-in-scope-a"], clients[0].Durables);
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("../keys/scope-a/nats")]
    [InlineData("")]
    public void AClientNameThatIsNoFileNameOfItsOwn_IsRefusedBeforeAnythingIsWritten(string name)
    {
        var config = new AgentConfig { Node = "node-a", StateDir = dir, Clients = [new ClientConfig(name)] };
        Assert.Throws<InvalidDataException>(() => ConfigLoader.EnsureLocalSeeds(config));
        Assert.Empty(Directory.GetFileSystemEntries(dir));
    }

    [Fact]
    public void ASeedFileReadableByOthers_IsRefused()
    {
        WriteSeed("keys/scope-a", "nats.nk");
        var path = Path.Combine(dir, "keys/scope-a", "nats.nk");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        Assert.Throws<InvalidDataException>(() => ConfigLoader.ReadSeed(path));
    }

    [Fact]
    public async Task Run_RefusesToStartWithoutARootKeyOrIdentityKey()
    {
        var scope = new ScopeConfig { Scope = "scope-a", Mailbox = "mbx0000000000a", Hubs = ["h1"], HubLeafUrls = ["nats-leaf://127.0.0.1:7422"] };
        var config = new AgentConfig { Node = "node-a", StateDir = dir, Scopes = [scope] };
        Assert.Equal(3, await AgentHost.RunAsync(config, CancellationToken.None));
    }

    private (string Seed, string Public) WriteSeed(string folder, string file)
    {
        var key = TestNodeSettings.NewUser();
        Directory.CreateDirectory(Path.Combine(dir, folder));
        var path = Path.Combine(dir, folder, file);
        File.WriteAllText(path, key.Seed + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return key;
    }
}
