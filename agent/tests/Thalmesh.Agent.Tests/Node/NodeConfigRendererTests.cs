using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Tests.Node;

/// <summary>The node server config: contract shape, and refusals of anything unsafe.</summary>
public sealed class NodeConfigRendererTests
{
    [Fact]
    public void Render_HasTheContractShape()
    {
        var scope = TestNodeSettings.Scope("scope-a", "nats-leaf://127.0.0.1:7422", "nats-leaf://127.0.0.1:7423");
        var host = new LocalClientUser("host", TestNodeSettings.NewUser().Public, ["host-inbox"]);
        var s = TestNodeSettings.Create("/state", "127.0.0.1:4222", "127.0.0.1:8222", [scope], host);
        var text = NodeConfigRenderer.Render(s);

        Assert.Contains("server_name: \"node-node-a\"", text);
        Assert.Contains("jetstream { store_dir: \"/state/js\", domain: \"n-node-a\", sync_interval: \"always\" }", text);
        Assert.Contains("ping_interval: \"5s\"\nping_max: 2\n", text);
        Assert.Contains("\"scope-a\" { users: [ { nkey: \"" + scope.AgentNKey + "\" } ] }", text);
        Assert.Contains("{ urls: [\"nats-leaf://127.0.0.1:7422\", \"nats-leaf://127.0.0.1:7423\"], account: \"scope-a\", no_randomize: true, nkey: \"" + scope.LeafSeed + "\" }", text);
        Assert.Contains("AGENT { jetstream: enabled, users: [ { nkey: \"" + s.AgentStateNKey + "\" } ] }", text);
        Assert.Contains("\"local.v1.out.>\", \"local.v1.ctl.envelope.get\", \"local.v1.ctl.roster.get\", \"local.v1.ctl.status\", \"local.v1.ctl.lease.get\", \"$JS", text);
        Assert.DoesNotContain("local.v1.ctl.>", text);
        Assert.DoesNotContain("role.hold", text);
        Assert.DoesNotContain("lease.sign", text);
        Assert.Contains("\"$JS.API.CONSUMER.MSG.NEXT.LOCAL_IN.host-inbox\"", text);
        Assert.Contains("subscribe: { allow: [\"_INBOX_host.>\", \"local.v1.evt.>\"] }", text);
        Assert.DoesNotContain("$KV", text);
        Assert.DoesNotContain("local.v1.in", text);
    }

    [Fact]
    public void Render_TheOtherSpellingIsTheSameListForOnlyItsScope()
    {
        var p = TestNodeSettings.Scope("scope-a", "nats-leaf://127.0.0.1:7422", "nats-leaf://127.0.0.1:7423");
        var w = TestNodeSettings.Scope("scope-b", "nats-leaf://127.0.0.1:7432", "nats-leaf://127.0.0.1:7433");
        var text = NodeConfigRenderer.Render(TestNodeSettings.Create("/s", "127.0.0.1:1", "127.0.0.1:2", [p, w]), s => s == "scope-a");

        Assert.Contains("urls: [\"nats-leaf://127.0.0.1:7422/\", \"nats-leaf://127.0.0.1:7423/\"], account: \"scope-a\", no_randomize: true", text);
        Assert.Contains("urls: [\"nats-leaf://127.0.0.1:7432\", \"nats-leaf://127.0.0.1:7433\"], account: \"scope-b\", no_randomize: true", text);
    }

    [Theory]
    [InlineData("listen not loopback")]
    [InlineData("monitor not loopback")]
    [InlineData("remote hub without TLS")]
    [InlineData("scope named local")]
    [InlineData("quote in a path")]
    [InlineData("client named agent")]
    [InlineData("seed is not a seed")]
    [InlineData("no hub")]
    [InlineData("bad scheme")]
    [InlineData("malformed url")]
    [InlineData("trailing slash")]
    [InlineData("duplicate hub")]
    [InlineData("duplicate client")]
    [InlineData("durable named like a client")]
    [InlineData("durable with a wildcard")]
    [InlineData("role of another scope")]
    [InlineData("the hubs' role")]
    [InlineData("role with a wildcard")]
    [InlineData("role listed twice")]
    [InlineData("same agent keys")]
    public void Render_RefusesUnsafeSettings(string what)
    {
        var scope = TestNodeSettings.Scope("scope-a", "nats-leaf://127.0.0.1:7422");
        var s = TestNodeSettings.Create("/state", "127.0.0.1:4222", "127.0.0.1:8222", [scope]);
        s = what switch
        {
            "listen not loopback" => s with { Listen = "0.0.0.0:4222" },
            "monitor not loopback" => s with { Monitor = "192.168.1.2:8222" },
            "remote hub without TLS" => s with { Scopes = [scope with { HubLeafUrls = ["nats-leaf://hub.example:7422"] }] },
            "scope named local" => s with { Scopes = [scope with { Scope = "local" }] },
            "quote in a path" => s with { StoreDir = "/state\"x" },
            "client named agent" => s with { Clients = [new LocalClientUser("agent", TestNodeSettings.NewUser().Public, [])] },
            "seed is not a seed" => s with { Scopes = [scope with { LeafSeed = scope.AgentNKey }] },
            "no hub" => s with { Scopes = [scope with { HubLeafUrls = [] }] },
            "bad scheme" => s with { Scopes = [scope with { HubLeafUrls = ["http://127.0.0.1:7422"] }] },
            "malformed url" => s with { Scopes = [scope with { HubLeafUrls = ["nats-leaf//127.0.0.1"] }] },
            "trailing slash" => s with { Scopes = [scope with { HubLeafUrls = ["nats-leaf://127.0.0.1:7422/"] }] },
            "duplicate hub" => s with { Scopes = [scope with { HubLeafUrls = ["nats-leaf://127.0.0.1:7422", "nats-leaf://127.0.0.1:7422"] }] },
            "duplicate client" => s with { Clients = [Client("host"), Client("host")] },
            "durable named like a client" => s with { Clients = [Client("host"), new LocalClientUser("tool", TestNodeSettings.NewUser().Public, ["host"])] },
            "durable with a wildcard" => s with { Clients = [new LocalClientUser("host", TestNodeSettings.NewUser().Public, ["host-in-*"])] },
            "role of another scope" => s with { Clients = [Client("host", new RoleGrant("scope-b", "dispatcher"))] },
            "the hubs' role" => s with { Clients = [Client("host", new RoleGrant("scope-a", "hub"))] },
            "role with a wildcard" => s with { Clients = [Client("host", new RoleGrant("scope-a", "*"))] },
            "role listed twice" => s with { Clients = [Client("host", new RoleGrant("scope-a", "dispatcher"), new RoleGrant("scope-a", "dispatcher"))] },
            _ => s with { AgentStateNKey = s.AgentNKey },
        };

        Assert.Throws<ArgumentException>(() => NodeConfigRenderer.Render(s));
    }

    private static LocalClientUser Client(string name, params RoleGrant[] roles) => new(name, TestNodeSettings.NewUser().Public, [], roles);

    [Fact]
    public void Render_AcceptsARemoteHubWithACaFile()
    {
        var scope = TestNodeSettings.Scope("scope-a", "tls://hub.example:7422") with { CaFile = "/state/ca.pem" };
        var text = NodeConfigRenderer.Render(TestNodeSettings.Create("/state", "127.0.0.1:4222", "127.0.0.1:8222", [scope]));
        Assert.Contains("tls: { ca_file: \"/state/ca.pem\" }", text);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ConfigFile_IsWrittenOwnerOnly()
    {
        var dir = Directory.CreateTempSubdirectory("thalmesh-agent-test-").FullName;
        var path = Path.Combine(dir, "node.conf");
        var scope = TestNodeSettings.Scope("scope-a", "nats-leaf://127.0.0.1:7422");
        await new NodeConfigFile(path, TestNodeSettings.Create(dir, "127.0.0.1:4222", "127.0.0.1:8222", [scope])).WriteAsync();

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Contains(scope.LeafSeed, await File.ReadAllTextAsync(path));
        Directory.Delete(dir, true);
    }
}
