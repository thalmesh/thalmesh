using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>Which client may take which role is the node server's decision, tested on a real one.</summary>
[Collection("nats-servers")]
public sealed class RolePermissionTests
{
    private const string Hold = "local.v1.ctl.role.hold.scope-a.dispatcher";

    [Fact]
    public async Task OnlyTheGrantedRoleOfTheGrantedClient_MayBeAskedFor()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1, hostRoles: [new RoleGrant("scope-a", "dispatcher")]);
        await using var host = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        Assert.Empty(await host.PublishAsync(Hold));
        Assert.Empty(await host.PublishAsync("local.v1.ctl.lease.get"));
        foreach (var other in new[] { "local.v1.ctl.role.hold.scope-a.assistant", "local.v1.ctl.role.hold.scope-b.dispatcher", "local.v1.ctl.role.hold.scope-a.dispatcher.x", "local.v1.ctl.lease.sign" })
        {
            Assert.Equal([Refused(other)], await host.PublishAsync(other));
        }

        await using var hub = await RawNatsClient.ConnectAsync(node.Server.Port, node.Hub);
        Assert.Equal([Refused(Hold)], await hub.PublishAsync(Hold));
    }

    // An agent that was updated finds its server on the old config, whose clients may publish all of local.v1.ctl.>.
    [Fact]
    public async Task AConfigInForce_BindsAClientThatConnectedUnderTheOldOne()
    {
        await using var node = await RenderedNode.StartAsync(hubs: 1);
        var path = node.Config.Path;
        var rendered = await File.ReadAllTextAsync(path);
        var reloader = new SignalReloader(node.Config.Settings.PidFile);
        var inForce = new ConfigInForce(new HttpClient(), node.Config.Settings, reloader, TimeProvider.System, _ => { });
        await inForce.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        await File.WriteAllTextAsync(path, rendered
            .Replace("\"local.v1.ctl.status\"", "\"local.v1.ctl.>\"", StringComparison.Ordinal)
            .Replace(NodeConfigRenderer.PermissionsTag(node.Config.Settings), "old", StringComparison.Ordinal));
        await reloader.ReloadAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(2));
        await using var host = await RawNatsClient.ConnectAsync(node.Server.Port, node.Host);
        Assert.Empty(await host.PublishAsync(Hold));
        await Assert.ThrowsAsync<TimeoutException>(() => inForce.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));

        // A config the server refuses is not in force, whatever it says.
        await File.WriteAllTextAsync(path, rendered + "\naccounts {");
        await reloader.ReloadAsync(CancellationToken.None);
        await Assert.ThrowsAsync<TimeoutException>(() => inForce.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));

        await node.Config.WriteAsync();
        await reloader.ReloadAsync(CancellationToken.None);
        await inForce.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Contains(Refused(Hold), await host.PublishAsync(Hold));
    }

    [Fact]
    public void TheTag_ChangesWithAnyPermission()
    {
        var scope = TestNodeSettings.Scope("scope-a", "nats-leaf://127.0.0.1:7422");
        var client = new LocalClientUser("host", TestNodeSettings.NewUser().Public, []);
        var s = TestNodeSettings.Create("/state", "127.0.0.1:4222", "127.0.0.1:8222", [scope], client);
        var tag = NodeConfigRenderer.PermissionsTag(s);
        Assert.Equal(tag, NodeConfigRenderer.PermissionsTag(s with { StoreDir = "/other" }));
        Assert.NotEqual(tag, NodeConfigRenderer.PermissionsTag(s with { Clients = [client with { Roles = [new RoleGrant("scope-a", "dispatcher")] }] }));
        Assert.NotEqual(tag, NodeConfigRenderer.PermissionsTag(s with { Clients = [client with { NKey = TestNodeSettings.NewUser().Public }] }));
    }

    private static string Refused(string subject) => "-ERR 'Permissions Violation for Publish to \"" + subject + "\"'";
}
