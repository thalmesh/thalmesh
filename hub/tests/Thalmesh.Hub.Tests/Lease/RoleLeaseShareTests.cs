using Thalmesh.Hub.Config;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>Which hub decides a role lease, and what every hub holds afterwards (contract 3.3).</summary>
public sealed class RoleLeaseShareTests
{
    private static readonly string Put = HubApi.LeasePut(LoopbackScope.Scope);

    [Fact]
    public async Task TwoNodesOnTwoHubsNeverBothGetTheRole()
    {
        await using var g = await HubGroup.StartTwoAsync();
        for (var epoch = 1ul; epoch <= 20; epoch++)
        {
            var a = g.PutAsync("hub-1", g.Lease("node-a", epoch));
            var b = g.PutAsync("hub-2", g.Lease("node-b", epoch));
            var won = await Task.WhenAll(a, b);
            Assert.True(won.Count(r => r.Ok) == 1, $"epoch {epoch}: {won[0]} / {won[1]}");

            // Without a copy round in between: the loser's own hub already names the winner.
            var holder = won[0].Ok ? "node-a" : "node-b";
            Assert.Equal((holder, epoch), await g.HeldAsync("hub-1"));
            Assert.Equal((holder, epoch), await g.HeldAsync("hub-2"));
            g.Clock.Advance(TimeSpan.FromMinutes(11));
        }
    }

    // nats-server's own clock stamps a stored lease and does not follow the test's, so this looks at the record that the
    // deciding hub holds, not at how long it lives.
    [Fact]
    public async Task ARenewalBehindTheOtherHubReachesTheDecidingOne()
    {
        await using var g = await HubGroup.StartTwoAsync();
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 1))).Ok);
        g.Clock.Advance(TimeSpan.FromMinutes(6));
        var renewal = g.Lease("node-b", 1);
        Assert.True((await g.PutAsync("hub-2", renewal)).Ok);
        Assert.Equal(renewal, await g.RecordAsync("hub-1"));
        Assert.Equal(renewal, await g.RecordAsync("hub-2"));
    }

    [Fact]
    public async Task WithoutTheFirstHubTheNextDecidesAndTheFirstCatchesUp()
    {
        await using var g = await HubGroup.StartTwoAsync();
        Assert.True((await g.PutAsync("hub-1", g.Lease("node-a", 1))).Ok);
        await g.RoundAsync();
        g.Cut("hub-1", "hub-2");
        Assert.False((await g.PutAsync("hub-2", g.Lease("node-b", 2))).Ok); // copied: node-a still holds it
        g.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 2))).Ok);
        Assert.Equal(("node-a", 1ul), await g.HeldAsync("hub-1"));

        g.Cut("hub-1", "hub-2", isCut: false);
        await g.RoundAsync();
        Assert.Equal(("node-b", 2ul), await g.HeldAsync("hub-1"));
        Assert.False((await g.PutAsync("hub-1", g.Lease("node-a", 1))).Ok);
    }

    [Theory]
    [InlineData("node-a", "node-b")]
    [InlineData("node-b", "node-a")]
    public async Task TwoHoldersOfOneEpochAfterASeparationBecomeTheSameOneOnEveryHub(string on1, string on2)
    {
        await using var g = await HubGroup.StartTwoAsync();
        g.Cut("hub-1", "hub-2");
        Assert.True((await g.PutAsync("hub-1", g.Lease(on1, 1))).Ok);
        Assert.True((await g.PutAsync("hub-2", g.Lease(on2, 1, TimeSpan.FromSeconds(5)))).Ok);
        g.Cut("hub-1", "hub-2", isCut: false);
        await g.RoundAsync();
        Assert.Equal(("node-a", 1ul), await g.HeldAsync("hub-1"));
        Assert.Equal(("node-a", 1ul), await g.HeldAsync("hub-2"));

        g.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await g.PutAsync(on1 == "node-a" ? "hub-1" : "hub-2", g.Lease("node-a", 1))).Ok);
        Assert.False((await g.PutAsync(on1 == "node-a" ? "hub-2" : "hub-1", g.Lease("node-b", 1))).Ok); // the loser learns it here
    }

    [Fact]
    public async Task HubsWithDifferentOrdersRefuseInsteadOfForwardingInACircle()
    {
        await using var g = await HubGroup.StartAsync(("hub-1", ["hub-2", "hub-1"]), ("hub-2", ["hub-1", "hub-2"]));
        await g.RoundAsync();
        foreach (var hub in new[] { "hub-1", "hub-2" })
        {
            g.Calls.Clear();
            var r = await g.PutAsync(hub, g.Lease("node-a", 1));
            Assert.False(r.Ok);
            Assert.EndsWith("try again", r.Reason, StringComparison.Ordinal);
            var put = Assert.Single(g.Calls, c => c.Subject == Put);
            Assert.True(put.Forwarded && put.From == hub, $"{put}");
        }

        Assert.Null(await g.HeldAsync("hub-1"));
        Assert.Null(await g.HeldAsync("hub-2"));
    }

    [Fact]
    public async Task AHubDecidesNothingBeforeItHasReadTheOthers()
    {
        string[] order = ["hub-1", "hub-2"];
        await using var g = await HubGroup.StartAsync(("hub-1", order), ("hub-2", order));
        await g.Hubs["hub-2"].Share!.RefreshAsync();
        g.Cut("hub-1", "hub-2");
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 3))).Ok);
        g.Cut("hub-1", "hub-2", isCut: false);

        var early = await g.PutAsync("hub-1", g.Lease("node-a", 1));
        Assert.False(early.Ok);
        Assert.EndsWith("try again", early.Reason, StringComparison.Ordinal);
        await g.RoundAsync();
        Assert.False((await g.PutAsync("hub-1", g.Lease("node-a", 4))).Ok); // node-b holds it
        Assert.Equal(("node-b", 3ul), await g.HeldAsync("hub-1"));
    }

    [Fact]
    public async Task AnOldCopiedLeaseDoesNotLiveAnotherTenMinutes()
    {
        await using var g = await HubGroup.StartTwoAsync();
        g.Cut("hub-1", "hub-2");
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 1))).Ok);
        g.Clock.Advance(TimeSpan.FromMinutes(11));
        g.Cut("hub-1", "hub-2", isCut: false);
        await g.RoundAsync();
        Assert.Equal(("node-b", 1ul), await g.HeldAsync("hub-1"));
        var take = await g.PutAsync("hub-1", g.Lease("node-a", 2));
        Assert.True(take.Ok, take.Reason);
    }
}
