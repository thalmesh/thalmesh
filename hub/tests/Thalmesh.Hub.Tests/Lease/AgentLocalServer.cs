using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// A node's own nats-server with the LOCAL account as the node agent renders it: the agent user unrestricted, and a
/// local client user "hub" with exactly the permissions the agent's NodeConfigRenderer.ClientPermissions gives a
/// local client (agent/src/Thalmesh.Agent.Nats/Node/NodeConfigRenderer.cs). Kept in step by hand until the hub and the
/// agent share one solution; the rendered block below is that method's output for the name "hub".
/// </summary>
internal sealed class AgentLocalServer : IAsyncDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("thalmesh-hub-local-");
    private NatsServerProcess server = null!;

    public TestKey Agent { get; } = TestKey.Create();

    public TestKey Hub { get; } = TestKey.Create();

    public string Url { get; private set; } = "";

    public static string HubPermissions =>
        "{ publish: { allow: [\"local.v1.out.>\", \"local.v1.ctl.envelope.get\", \"local.v1.ctl.roster.get\", \"local.v1.ctl.status\", "
        + "\"local.v1.ctl.lease.get\", \"$JS.API.STREAM.INFO.LOCAL_IN\", \"local.v1.ctl.lease.sign\", "
        + "\"$JS.API.CONSUMER.CREATE.LOCAL_IN.hub.>\", \"$JS.API.CONSUMER.CREATE.LOCAL_IN.hub\", "
        + "\"$JS.API.CONSUMER.DURABLE.CREATE.LOCAL_IN.hub\", \"$JS.API.CONSUMER.INFO.LOCAL_IN.hub\", "
        + "\"$JS.API.CONSUMER.MSG.NEXT.LOCAL_IN.hub\", \"$JS.ACK.LOCAL_IN.hub.>\"] }, "
        + "subscribe: { allow: [\"_INBOX_hub.>\", \"local.v1.evt.>\"] } }";

    public static async Task<AgentLocalServer> StartAsync()
    {
        var bin = TestData.NatsServer() ?? throw new InvalidOperationException(
            "nats-server not found: run hub/scripts/fetch-tools.sh (these tests never skip)");
        var s = new AgentLocalServer();
        var listen = NatsServerProcess.FreeAddress();
        var conf = $$"""
            server_name: "node-local-test"
            listen: "{{listen}}"
            accounts {
              LOCAL {
                users: [
                  { nkey: "{{s.Agent.Public}}" }
                  { nkey: "{{s.Hub.Public}}", permissions: {{HubPermissions}} }
                ]
              }
            }
            """;
        var path = Path.Combine(s.dir.FullName, "node.conf");
        await File.WriteAllTextAsync(path, conf);
        s.server = await NatsServerProcess.StartAsync(bin, path, listen);
        s.Url = "nats://" + listen;
        return s;
    }

    public async ValueTask DisposeAsync()
    {
        await server.DisposeAsync();
        dir.Delete(recursive: true);
    }
}
