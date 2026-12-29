using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Tests.Config;

/// <summary>Inputs the renderer must refuse, and the scope boundary it must keep.</summary>
public sealed class RenderRejectsTests
{
    private static readonly RosterSnapshot A = TestData.Roster("scope-a");
    private static readonly RosterSnapshot B = TestData.Roster("scope-b");

    public static TheoryData<string, Func<HubSettings, HubSettings>, string> SettingsCases => new()
    {
        { "client listen off loopback", s => s with { Listen = "0.0.0.0:4223" }, "loopback" },
        { "monitor off loopback", s => s with { Monitor = "192.0.2.1:8223" }, "loopback" },
        { "no leaf advertise", s => s with { LeafAdvertise = "" }, "leaf_advertise" },
        { "listeners off loopback without tls", s => s with { Tls = null }, "without tls" },
        { "leaf off loopback without tls", s => s with { Tls = null, WebSocket = null }, "leaf_listen without tls" },
        { "bad state user", s => s with { Scopes = [s.Scopes[0] with { StateUser = "UNOPE" }, s.Scopes[1]] }, "state_user" },
        { "state user equals service user", s => s with { Scopes = [s.Scopes[0] with { StateUser = s.Scopes[0].ServiceUser }, s.Scopes[1]] }, "state_user" },
        { "bad size", s => s with { Limits = new ServerLimits { MaxFile = "lots" } }, "size" },
        { "bad service user", s => s with { Scopes = [s.Scopes[0] with { ServiceUser = "UNOPE" }, s.Scopes[1]] }, "service_user" },
        { "reserved scope", s => s with { Scopes = [s.Scopes[0] with { Scope = "local" }] }, "not valid" },
        { "no scopes", s => s with { Scopes = [] }, "no scopes" },
        { "node not a hub", s => s with { Scopes = [s.Scopes[0] with { Node = "app-1" }, s.Scopes[1]] }, "not one of the scope's hubs" },
        { "two node ids", s => s with { Scopes = [s.Scopes[0], s.Scopes[1] with { Node = "node-x" }] }, "one domain" },
        { "service user is a node's key", s => s with { Scopes = [s.Scopes[0] with { ServiceUser = A.Nodes[1].NKey }, s.Scopes[1]] }, "two users" },
        { "state user is an admin's key", s => s with { Scopes = [s.Scopes[0] with { StateUser = A.Admins[0].NatsUser }, s.Scopes[1]] }, "two users" },
    };

    [Theory]
    [MemberData(nameof(SettingsCases))]
    public void RejectsSettings(string name, Func<HubSettings, HubSettings> mutate, string want)
    {
        var e = Assert.Throws<InvalidDataException>(() => HubConfigRenderer.Render([A, B], mutate(TestData.Settings())));
        Assert.True(e.Message.Contains(want, StringComparison.Ordinal), $"{name}: {e.Message}");
    }

    [Fact]
    public void RejectsAScopeWhoseHubAccountCollides()
    {
        var x = A with { Scope = "x" };
        var xHub = B with { Scope = "x-hub" };
        var s = TestData.Settings() with
        {
            Scopes = [TestData.Settings().Scopes[0] with { Scope = "x" }, TestData.Settings().Scopes[1] with { Scope = "x-hub" }],
        };
        var e = Assert.Throws<InvalidDataException>(() => HubConfigRenderer.Render([x, xHub], s));
        Assert.Contains("collides", e.Message);
    }

    [Fact]
    public void NoUserButTheHubServiceTouchesKvOrStreamApis()
    {
        var conf = HubConfigRenderer.Render([A, B], TestData.Settings());
        foreach (var forbidden in new[] { "$KV", "DIRECT.GET", ".STREAM.", "_INBOX.>" })
        {
            Assert.DoesNotContain(forbidden, conf);
        }

        Assert.Contains("\"scope-a-hub\" {", conf);
        Assert.Contains("allowed_connection_types: [\"LEAFNODE\"]", conf);
        Assert.Contains("allowed_connection_types: [\"WEBSOCKET\"]", conf);
    }

    [Fact]
    public void RejectsAnUnconfiguredScopesRoster()
    {
        var s = TestData.Settings() with { Scopes = [TestData.Settings().Scopes[0]] };
        var e = Assert.Throws<InvalidDataException>(() => HubConfigRenderer.Render([A, B], s));
        Assert.Contains("not configured", e.Message);
    }

    [Fact]
    public void RejectsAMissingRoster()
    {
        var e = Assert.Throws<InvalidDataException>(() => HubConfigRenderer.Render([A], TestData.Settings()));
        Assert.Contains("no roster for scope scope-b", e.Message);
    }

    [Theory]
    [InlineData("bad mailbox", "mailbox")]
    [InlineData("bad nkey", "NKEY")]
    [InlineData("bad kind", "kind")]
    [InlineData("repeated mailbox", "repeats")]
    public void RejectsMalformedRosters(string what, string want)
    {
        var n = A.Nodes[2];
        var bad = what switch
        {
            "bad mailbox" => n with { Mailbox = "Short" },
            "bad nkey" => n with { NKey = "UABC" },
            "bad kind" => n with { Kind = "admin" },
            _ => n with { Mailbox = A.Nodes[0].Mailbox },
        };
        var roster = A with { Nodes = [A.Nodes[0], A.Nodes[1], bad] };
        var e = Assert.Throws<InvalidDataException>(() => HubConfigRenderer.Render([roster, B], TestData.Settings()));
        Assert.Contains(want, e.Message);
    }

    [Fact]
    public void AScopeAServerHasNothingOfScopeB()
    {
        var s = TestData.Settings() with { Scopes = [TestData.Settings().Scopes[0]] };
        var conf = HubConfigRenderer.Render([A], s);
        Assert.DoesNotContain("scope-b", conf);
        foreach (var n in B.Nodes)
        {
            Assert.DoesNotContain(n.NKey, conf);
            Assert.DoesNotContain(n.Mailbox, conf);
        }

        Assert.DoesNotContain(TestData.Settings().Scopes[1].ServiceUser, conf);
    }

    [Fact]
    public void ARevokedNodeHasNoUser()
    {
        var revoked = A.Nodes[2];
        var conf = HubConfigRenderer.Render([A with { Nodes = [A.Nodes[0], A.Nodes[1]] }, B], TestData.Settings());
        Assert.DoesNotContain(revoked.NKey, conf);
        Assert.DoesNotContain(revoked.Mailbox, conf);
    }

    [Fact]
    public void NodePermissionsCoverOnlyItsOwnConsumersAndRoles()
    {
        var p = PermissionRules.ForNode("scope-a", "hub-node-a", A.Nodes[1]);
        Assert.Contains("$JS.API.CONSUMER.MSG.NEXT.MAIL.mb-n6sia6tfe732nvp7jrq5", p.Publish);
        Assert.Contains("$JS.API.CONSUMER.MSG.NEXT.MAIL.role-assistant", p.Publish);
        Assert.Contains("$JS.hub-node-a.API.CONSUMER.MSG.NEXT.MAIL.role-assistant", p.Publish);
        Assert.Contains("scope-a.hub.roster.put", p.Publish);
        Assert.Contains("scope-a.hub.lease.get", p.Publish);
        Assert.DoesNotContain(p.Publish, x => x.Contains(A.Nodes[0].Mailbox, StringComparison.Ordinal));
        Assert.DoesNotContain(p.Publish, x => x.StartsWith("$KV", StringComparison.Ordinal));
        Assert.Equal(["_INBOX_n6sia6tfe732nvp7jrq5.>", "scope-a.hub.roster.watch"], p.Subscribe);
        var admin = PermissionRules.ForAdmin("scope-a", A.Admins[0]);
        Assert.Equal(HubApi.Requests("scope-a"), admin.Publish);
        Assert.Equal(["_INBOX_0f1e2d3c4b5a69788796a5b4c3d2e1f0.>"], admin.Subscribe);
    }
}
