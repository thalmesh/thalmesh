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
    public async Task ADeadHolderDoesNotDisplaceALivingOneAfterASeparation()
    {
        await using var g = await HubGroup.StartTwoAsync();
        g.Cut("hub-1", "hub-2");
        Assert.True((await g.PutAsync("hub-1", g.Lease("node-a", 1))).Ok);
        Assert.True((await g.PutAsync("hub-1", g.Lease("node-a", 2))).Ok); // the higher epoch and the smaller id, and gone
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 1))).Ok);
        g.Clock.Advance(TimeSpan.FromMinutes(13));
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 1))).Ok);
        g.Cut("hub-1", "hub-2", isCut: false);
        await g.RoundAsync();
        Assert.Equal(("node-b", 1ul), await g.HeldAsync("hub-1"));
        Assert.Equal(("node-b", 1ul), await g.HeldAsync("hub-2"));
    }

    [Fact]
    public async Task AHubWithoutTheOthersRosterInFullDecidesNothing()
    {
        string[] order = ["hub-1", "hub-2"];
        await using var g = await HubGroup.StartAsync(("hub-1", order), ("hub-2", order));
        g.Behind.Add(("hub-1", "hub-2")); // hub-1 may not know every role yet
        await g.RoundAsync();
        Assert.EndsWith("(it does not have the full roster of hub-2); try again", (await g.PutAsync("hub-1", g.Lease("node-a", 1))).Reason, StringComparison.Ordinal);
        g.Behind.Clear();
        await g.RoundAsync();
        Assert.True((await g.PutAsync("hub-1", g.Lease("node-a", 1))).Ok);
        g.Behind.Add(("hub-1", "hub-2")); // while the roster is read again nothing changes
        await g.RoundAsync();
        Assert.True((await g.PutAsync("hub-1", g.Lease("node-a", 2))).Ok);
    }

    [Fact]
    public async Task APutThatThisHubCouldNotHoldItselfIsNotForwarded()
    {
        await using var g = await HubGroup.StartTwoAsync();
        g.Calls.Clear();
        Assert.Contains("in the future", (await g.PutAsync("hub-2", g.Lease("node-a", 1, TimeSpan.FromMinutes(3)))).Reason, StringComparison.Ordinal);
        Assert.Contains("behind this hub's clock", (await g.PutAsync("hub-2", g.Lease("node-a", 1, TimeSpan.FromMinutes(-3)))).Reason, StringComparison.Ordinal);
        Assert.False((await g.PutAsync("hub-2", g.Records.Lease(HubGroup.Role, "hub-1", 1))).Ok); // not allowed the role
        Assert.Empty(g.Calls);
    }

    // Which of the two is over depends on the clock near the end of a lease: here hub-2's is 2 minutes off, node-a is
    // gone for 13 minutes, and node-b lives. For a while the hubs may prefer different ones; then they agree.
    [Theory]
    [InlineData(-2, "hub-1", "hub-2")]
    [InlineData(-2, "hub-2", "hub-1")]
    [InlineData(2, "hub-1", "hub-2")]
    [InlineData(2, "hub-2", "hub-1")]
    [InlineData(-2, "both", "at once")]
    public async Task HubsWhoseClocksDifferEndWithTheSameHolder(int minutes, string first, string second)
    {
        await using var g = await HubGroup.StartTwoAsync();
        g.Offsets["hub-2"] = TimeSpan.FromMinutes(minutes);
        g.Cut("hub-1", "hub-2");
        Assert.True((await g.PutAsync("hub-1", g.Lease("node-a", 1))).Ok);
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 1))).Ok);
        g.Clock.Advance(TimeSpan.FromMinutes(13));
        Assert.True((await g.PutAsync("hub-2", g.Lease("node-b", 1))).Ok);
        g.Cut("hub-1", "hub-2", isCut: false);

        var epoch = 1ul;
        for (var i = 0; i < 4; i++)
        {
            if (first == "both")
            {
                await Task.WhenAll(g.Hubs.Values.Select(h => h.Share!.RefreshAsync()));
            }
            else
            {
                await g.Hubs[first].Share!.RefreshAsync();
                await g.Hubs[second].Share!.RefreshAsync();
            }

            g.Clock.Advance(TimeSpan.FromMinutes(1));
            if (!(await g.PutAsync("hub-2", g.Lease("node-b", epoch))).Ok && await g.HeldAsync("hub-1") is { Holder: "node-a" })
            {
                epoch = 2; // node-b learned that it lost, and takes the role again
            }
        }

        g.Clock.Advance(TimeSpan.FromSeconds(1));
        var last = await g.PutAsync("hub-2", g.Lease("node-b", epoch));
        Assert.True(last.Ok, last.Reason);
        Assert.Equal(("node-b", epoch), await g.HeldAsync("hub-1"));
        Assert.Equal(("node-b", epoch), await g.HeldAsync("hub-2"));
    }

    [Fact]
    public async Task ARefusalForAClockNamesTheHubAndBothTimes()
    {
        await using var g = await HubGroup.StartTwoAsync();
        g.Offsets["hub-1"] = TimeSpan.FromHours(1);
        var refused = await g.PutAsync("hub-2", g.Lease("node-a", 1));
        Assert.False(refused.Ok);
        var now = g.Clock.GetUtcNow();
        Assert.StartsWith("hub-1: renewed_at ", refused.Reason, StringComparison.Ordinal);
        Assert.Contains($"{now:yyyy-MM-ddTHH:mm:ss}Z", refused.Reason, StringComparison.Ordinal);
        Assert.Contains($"{now.AddHours(1):yyyy-MM-ddTHH:mm:ss}Z", refused.Reason, StringComparison.Ordinal);
    }
}
