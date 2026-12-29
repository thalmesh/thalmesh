using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;
using Thalmesh.Hub.Service;

namespace Thalmesh.Hub.Tests.Service;

/// <summary>Which config changes leave live leaf links with rights they should no longer have.</summary>
public sealed class ConfUsersTests
{
    private static readonly RosterSnapshot A = TestData.Roster("scope-a");
    private static readonly RosterSnapshot B = TestData.Roster("scope-b");

    private static string Render(RosterSnapshot a) => HubConfigRenderer.Render([a, B], TestData.Settings());

    [Fact]
    public void ARemovedUserOrNarrowedRightsCountAddingDoesNot()
    {
        var full = Render(A);
        Assert.False(ConfUsers.Changed(full, full));
        Assert.True(ConfUsers.Changed(full, Render(A with { Nodes = A.Nodes.Take(2).ToList() })));
        var noRoles = A with { Nodes = A.Nodes.Select(n => n.Id == "node-b" ? n with { Roles = ["hub"] } : n).ToList() };
        Assert.True(ConfUsers.Changed(full, Render(noRoles)));
        Assert.False(ConfUsers.Changed(Render(A with { Nodes = A.Nodes.Take(2).ToList() }), full));
    }
}
