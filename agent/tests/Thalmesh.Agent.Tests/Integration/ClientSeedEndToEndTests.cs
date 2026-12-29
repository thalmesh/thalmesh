using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Agent.Host;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// From the agent's config file to a client's consumer, with nothing prepared by hand but the leaf seed that pairing
/// writes: the agent creates the host client's seed, and the host connects with it and runs its listed durables.
/// </summary>
[Collection("nats-servers")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class ClientSeedEndToEndTests
{
    [Fact]
    public async Task TheHostConnectsWithTheSeedTheAgentWrote_AndRunsItsDurables()
    {
        const string scope = "a-scope-name-of-the-full-32-char"; // 32, the longest a scope may be
        var dir = NatsServerProcess.NewDir("node-a");
        var port = NatsServerProcess.FreePort();
        PrivateFiles.WriteAtomic(Path.Combine(dir, "keys", scope, "nats.nk"), TestNodeSettings.NewUser().Seed + "\n");
        var path = Path.Combine(dir, "agent.json");
        await File.WriteAllTextAsync(path, $$"""
            {
              "node": "node-a", "state_dir": "{{dir}}",
              "listen": "127.0.0.1:{{port}}", "monitor": "127.0.0.1:{{NatsServerProcess.FreePort()}}",
              "clients": [ { "name": "host", "durables": ["host-in-{{scope}}", "worker-in-{{scope}}"] } ],
              "scopes": [ { "scope": "{{scope}}", "mailbox": "mbx0000000000a", "hubs": ["h1"],
                            "hub_leaf_urls": ["nats-leaf://127.0.0.1:{{NatsServerProcess.FreePort()}}"] } ]
            }
            """);

        // What `thalmesh-agent render-config` does.
        var config = await ConfigLoader.LoadAsync(path);
        ConfigLoader.EnsureLocalSeeds(config);
        var conf = Path.Combine(dir, "server", "server.conf");
        Directory.CreateDirectory(Path.GetDirectoryName(conf)!);
        await new NodeConfigFile(conf, ConfigLoader.ToNodeSettings(config)).WriteAsync();
        using var server = await NatsServerProcess.StartFileAsync(dir, port, conf);

        await using var agent = await ConnectAsync(server, ConfigLoader.AgentSeedFile(config), "_INBOX_agent");
        await using var agentState = await ConnectAsync(server, ConfigLoader.AgentStateSeedFile(config), "_INBOX_agent");
        await NodeStorage.OpenAsync(new NatsJSContext(agentState), new NatsJSContext(agent));
        await new NatsJSContext(agent).PublishAsync("local.v1.in." + scope + ".tab.say", new byte[] { 7 });

        await using var host = await ConnectAsync(server, Path.Combine(dir, "local", "host.nk"), "_INBOX_host");
        foreach (var durable in new[] { "host-in-" + scope, "worker-in-" + scope })
        {
            Assert.Equal([7], await PullOneAsync(new NatsJSContext(host), durable, scope));
        }
    }

    // The filters of a handler with more than one kind: such a consumer is created on the subject without a filter.
    private static async Task<byte[]> PullOneAsync(NatsJSContext js, string durable, string scope)
    {
        var consumer = await js.CreateOrUpdateConsumerAsync("LOCAL_IN", new ConsumerConfig(durable)
        {
            AckPolicy = ConsumerConfigAckPolicy.Explicit,
            FilterSubjects = ["local.v1.in." + scope + ".tab.say", "local.v1.in." + scope + ".inbox.put"],
        });
        var msg = await consumer.NextAsync(NATS.Client.Core.NatsRawSerializer<byte[]>.Default, new NatsJSNextOpts { Expires = TimeSpan.FromSeconds(5) });
        Assert.NotNull(msg);
        await msg.AckAsync();
        return msg.Data!;
    }

    private static async Task<NATS.Client.Core.NatsConnection> ConnectAsync(NatsServerProcess server, string seedFile, string inboxPrefix)
    {
        var connection = new NATS.Client.Core.NatsConnection(NATS.Client.Core.NatsOpts.Default with
        {
            Url = server.Url,
            AuthOpts = NATS.Client.Core.NatsAuthOpts.Default with { NKey = ConfigLoader.PublicOf(seedFile), Seed = ConfigLoader.ReadSeed(seedFile) },
            InboxPrefix = inboxPrefix,
            SerializerRegistry = RawRegistry.Instance,
            RequestTimeout = TimeSpan.FromSeconds(3),
        });
        await connection.ConnectAsync();
        return connection;
    }
}
