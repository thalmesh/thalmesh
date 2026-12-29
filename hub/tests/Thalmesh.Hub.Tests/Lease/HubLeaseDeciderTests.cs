using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Lease;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>Lease and epoch fencing for the hub role between a scope's hubs, on a fake clock.</summary>
public sealed class HubLeaseDeciderTests
{
    private static readonly string[] Order = ["hub-1", "hub-2", "hub-3"];
    private static readonly HashSet<string> All = [.. Order];
    private static readonly HashSet<string> None = [];
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private static (FakeTimeProvider Clock, HubLeaseDecider D) Make(string self)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(20000));
        return (clock, new HubLeaseDecider(self, clock, Ten));
    }

    [Fact]
    public void WithNoLeaseThePreferredHubTakesEpochOneOnceEveryHubAnswered()
    {
        var (clock, first) = Make("hub-1");
        Assert.Equal(LeaseAction.StandBy, first.Decide([], Order, new HashSet<string> { "hub-1", "hub-2" }, true).Action);
        var r = first.Decide([], Order, All, true);
        Assert.Equal((LeaseAction.TakeOver, 1UL), (r.Action, r.Epoch));
        var (clock2, second) = Make("hub-2");
        Assert.Equal(LeaseAction.StandBy, second.Decide([], Order, All, true).Action);
        clock2.Advance(Ten);
        Assert.Equal((LeaseAction.TakeOver, 1UL), (second.Decide([], Order, None, true).Action, 1UL));
    }

    [Fact]
    public void HoldingStartsOnlyWithAnAcceptedPut()
    {
        var (_, d) = Make("hub-1");
        Assert.Equal(LeaseAction.TakeOver, d.Decide([], Order, All, true).Action);
        Assert.False(d.Holding);
        d.Accepted(0, 3);
        Assert.False(d.Holding);
        d.Decide([], Order, All, true);
        d.Accepted(2, 3);
        Assert.False(d.Holding); // one hub of three refusing is not holding
        d.Decide([], Order, All, true);
        d.Accepted(3, 3);
        Assert.True(d.Holding);
        d.Decide([new LeaseView("hub-1", 1, 1)], Order, All, true);
        d.Failed();
        Assert.False(d.Holding);
    }

    [Fact]
    public void TheHolderRenewsAtItsEpochAndNeverYields()
    {
        var (_, d) = Make("hub-2");
        var r = d.Decide([new LeaseView("hub-2", 4, 100)], Order, new HashSet<string> { "hub-3" }, true);
        Assert.Equal((LeaseAction.Renew, 4UL), (r.Action, r.Epoch));
        d.Accepted(1, 1);
        Assert.Equal(LeaseAction.Renew, d.Decide([new LeaseView("hub-2", 4, 100)], Order, All, true).Action); // hub-1 is back
        Assert.True(d.Holding);
    }

    [Fact]
    public void AWarmHubTakesOverOnlyAfterTenMinutesWithoutRenewal()
    {
        var (clock, d) = Make("hub-2");
        Assert.Equal(LeaseAction.StandBy, d.Decide([new LeaseView("hub-1", 3, 100)], Order, All, true).Action);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(LeaseAction.StandBy, d.Decide([new LeaseView("hub-1", 3, 200)], Order, All, true).Action);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(LeaseAction.StandBy, d.Decide([new LeaseView("hub-1", 3, 200)], Order, All, true).Action);
        clock.Advance(TimeSpan.FromMinutes(1));
        var r = d.Decide([new LeaseView("hub-1", 3, 200)], Order, All, true);
        Assert.Equal((LeaseAction.TakeOver, 4UL), (r.Action, r.Epoch));
    }

    [Fact]
    public void ThePreferredHubTakesTheRoleBackItselfOnceCaughtUpAndItsLeasePathIsProven()
    {
        var (_, d) = Make("hub-1");
        var seen = new[] { new LeaseView("hub-2", 5, 100) };
        Assert.Equal(LeaseAction.StandBy, d.Decide(seen, Order, All, caughtUp: false, failBackReady: true).Action);
        Assert.Equal(LeaseAction.StandBy, d.Decide(seen, Order, All, caughtUp: true, failBackReady: false).Action);
        var r = d.Decide(seen, Order, All, caughtUp: true, failBackReady: true);
        Assert.Equal((LeaseAction.TakeOver, 6UL, true), (r.Action, r.Epoch, r.FailBack));

        var (_, d3) = Make("hub-3"); // a less preferred hub never takes a fresh lease, ready or not
        Assert.Equal(LeaseAction.StandBy, d3.Decide(seen, Order, All, caughtUp: true, failBackReady: true).Action);
    }

    [Fact]
    public void TheOldHolderFencesItselfOnAHigherEpoch()
    {
        var (_, d) = Make("hub-2");
        Assert.Equal(LeaseAction.Renew, d.Decide([new LeaseView("hub-2", 5, 100)], Order, None, true).Action);
        d.Accepted(1, 1);
        var r = d.Decide([new LeaseView("hub-2", 5, 100), new LeaseView("hub-1", 6, 1)], Order, All, true);
        Assert.Equal(LeaseAction.Fence, r.Action);
        Assert.False(d.Holding);
        Assert.Equal(LeaseAction.StandBy, d.Decide([new LeaseView("hub-1", 6, 2)], Order, All, true).Action);
    }

    [Fact]
    public void ATieOnEpochGoesToTheBetterRankedHolderAndTheLatestRenewal()
    {
        var (clock, d3) = Make("hub-3");
        var noHub2 = new HashSet<string> { "hub-1", "hub-3" };
        Assert.Equal(LeaseAction.StandBy, d3.Decide([new LeaseView("hub-1", 2, 1)], Order, noHub2, true).Action);
        clock.Advance(Ten);
        Assert.Equal(LeaseAction.TakeOver, d3.Decide([new LeaseView("hub-1", 2, 1)], Order, noHub2, true).Action);
        d3.Accepted(2, 2);
        var both = new[] { new LeaseView("hub-3", 3, 1), new LeaseView("hub-2", 3, 1) };
        Assert.Equal(LeaseAction.Fence, d3.Decide(both, Order, All, true).Action);

        var (_, d2) = Make("hub-2");
        var r = d2.Decide([new LeaseView("hub-2", 7, 1), new LeaseView("hub-2", 7, 9)], Order, None, true);
        Assert.Equal((LeaseAction.Renew, 7UL), (r.Action, r.Epoch));
    }

    [Fact]
    public void AHolderThatIsNoLongerAValidHubIsTakenOverAtOnceByTheBestReadyHub()
    {
        var (_, d1) = Make("hub-1");
        var r = d1.Decide([new LeaseView("node-gone", 7, 1)], Order, All, true);
        Assert.Equal((LeaseAction.TakeOver, 8UL), (r.Action, r.Epoch));
        var (clock, d2) = Make("hub-2");
        Assert.Equal(LeaseAction.StandBy, d2.Decide([new LeaseView("node-gone", 7, 1)], Order, All, true).Action);
        Assert.Equal(LeaseAction.TakeOver, d2.Decide([new LeaseView("node-gone", 7, 1)], Order, new HashSet<string> { "hub-2", "hub-3" }, true).Action);
        clock.Advance(Ten * 2);
        Assert.Equal(LeaseAction.TakeOver, d2.Decide([new LeaseView("node-gone", 7, 1)], Order, All, true).Action); // hub-1 never took it
    }

    [Fact]
    public void AVoidLeaseKeepsItsEpochAndIsTakenOverWithTheNextOne()
    {
        // The lease of hub-2 no longer verifies (holder revoked or re-enrolled): it is void, not absent.
        var (_, d) = Make("hub-1");
        var r = d.Decide([new LeaseView("hub-2", 9, 1, HolderValid: false)], Order, All, true);
        Assert.Equal((LeaseAction.TakeOver, 10UL), (r.Action, r.Epoch));
        var (_, d2) = Make("hub-2");
        var own = d2.Decide([new LeaseView("hub-2", 9, 1, HolderValid: false)], Order, new HashSet<string> { "hub-2" }, true);
        Assert.Equal((LeaseAction.TakeOver, 10UL), (own.Action, own.Epoch));
    }

    [Fact]
    public void ANodeOutsideTheHubOrderNeverTakesTheRole()
    {
        var (clock, d) = Make("node-x");
        clock.Advance(Ten * 3);
        Assert.Equal(LeaseAction.StandBy, d.Decide([], Order, All, true).Action);
        Assert.Equal(LeaseAction.StandBy, d.Decide([new LeaseView("node-gone", 7, 1)], Order, All, true).Action);
    }
}
