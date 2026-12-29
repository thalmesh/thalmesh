using Thalmesh.Hub.Config;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Config;

/// <summary>Which other hubs get a peer user rendered: never one whose reply prefix another user receives on.</summary>
public sealed class PeerRenderTests
{
    [Fact]
    public void AHubWhoseIdIsAnotherUsersInboxGetsNoPeerUser()
    {
        var roster = TestData.Roster("scope-a");
        var settings = TestData.Settings();
        var own = settings.Scopes.Single(s => s.Scope == "scope-a").Node;
        var template = roster.Nodes.First(n => n.Id != own && n.Mailbox.Length > 0);
        var victim = roster.Nodes.First(n => n.Id != own && n.Id != template.Id && n.Mailbox.Length > 0);
        var good = TestKey.Create().Public;
        var colliding = TestKey.Create().Public;
        var reserved = TestKey.Create().Public;
        var nodes = roster.Nodes.Select(n => n.Id == template.Id ? n with { PeerNatsUser = good } : n).ToList();
        nodes.Add(template with { Id = victim.Mailbox, Mailbox = "aaaaaaaaaaaaaaaaaaaa", NKey = TestKey.Create().Public, PeerNatsUser = colliding });
        nodes.Add(template with { Id = "hubsvc", Mailbox = "bbbbbbbbbbbbbbbbbbbb", NKey = TestKey.Create().Public, PeerNatsUser = reserved });
        var withPeers = roster with { Nodes = nodes, Hubs = [.. roster.Hubs.Union([template.Id, victim.Mailbox, "hubsvc"])] };

        var conf = HubConfigRenderer.Render([withPeers, TestData.Roster("scope-b")], settings);
        Assert.Contains(good, conf, StringComparison.Ordinal);
        Assert.DoesNotContain(colliding, conf, StringComparison.Ordinal);
        Assert.DoesNotContain(reserved, conf, StringComparison.Ordinal);
    }
}
