using Thalmesh.Agent.Host;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Agent.Tests.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>A stop at any moment of the agent's start against a real node server ends it cleanly.</summary>
[Collection("nats-servers")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class StopDuringStartEndToEndTests
{
    private const string Mailbox = "mbx0000000000a";

    // The connection freezes at the nth piece of the agent's traffic and the stop comes right then, for every n until
    // the agent gets through its start. One stop that finds it running proves little (it may fall just between the
    // start and the run), so three in a row must.
    [Fact]
    public async Task AStopAnywhereInTheStart_EndsWithOneLineAndExitCodeZero()
    {
        using var scope = new RealScope(new Dictionary<string, string> { ["node-a"] = Mailbox }, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        PrivateFiles.WriteAtomic(Path.Combine(scope.StateDir("node-a"), "keys", RealScope.Scope, "nats.nk"), TestNodeSettings.NewUser().Seed + "\n");
        var serverConfig = await LoadAsync(scope, NatsServerProcess.FreePort());
        ConfigLoader.EnsureLocalSeeds(serverConfig);
        var dir = Directory.CreateDirectory(Path.Combine(scope.StateDir("node-a"), "server")).FullName;
        var conf = Path.Combine(dir, "server.conf");
        await new NodeConfigFile(conf, ConfigLoader.ToNodeSettings(serverConfig)).WriteAsync();
        using var server = await NatsServerProcess.StartFileAsync(dir, int.Parse(serverConfig.Listen.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture), conf);

        var stoppedInStart = 0;
        var running = 0;
        for (var n = 1; running < 3; n++)
        {
            Assert.True(n < 200, "the agent never got through its start");
            var line = await StartAndStopAtAsync(scope, server.Port, n);
            if (line.Length == 0)
            {
                running++;
                continue;
            }

            running = 0;
            Assert.Equal("thalmesh-agent: stopped before it had started; exiting.", line);
            stoppedInStart++;
        }

        // Three connections, then the roster copy and the storage: far more than the connects alone.
        Assert.True(stoppedInStart > 10, $"only {stoppedInStart} moments of the start were tried");
    }

    // The agent's own lines when it is stopped at the nth piece of its traffic; empty when it was already running.
    private static async Task<string> StartAndStopAtAsync(RealScope scope, int serverPort, int n)
    {
        using var stop = new CancellationTokenSource();
        var port = NatsServerProcess.FreePort();
        using var proxy = new FreezingProxy(port, serverPort, n, stop.Cancel);
        var output = new StringWriter();
        var config = await LoadAsync(scope, port);

        Assert.Equal(0, await AgentHost.RunAsync(config, output, stop.Token).WaitAsync(TimeSpan.FromSeconds(20)));
        return output.ToString().Trim();
    }

    private static async Task<AgentConfig> LoadAsync(RealScope scope, int port)
    {
        var path = Path.Combine(scope.Dir, "agent.json");
        await File.WriteAllTextAsync(path, $$"""
            {
              "node": "node-a", "state_dir": "{{scope.StateDir("node-a")}}",
              "listen": "127.0.0.1:{{port}}", "monitor": "127.0.0.1:{{NatsServerProcess.FreePort()}}", "clients": [],
              "scopes": [ { "scope": "{{RealScope.Scope}}", "mailbox": "{{Mailbox}}", "hubs": ["h1"],
                            "root_public_key": "{{Convert.ToHexStringLower(scope.Root.PublicKey.ToBytes())}}",
                            "hub_leaf_urls": ["nats-leaf://127.0.0.1:{{NatsServerProcess.FreePort()}}"] } ]
            }
            """);
        return await ConfigLoader.LoadAsync(path);
    }
}
