using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Lease;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>When a preferred hub may try a fail-back: proven lease path, own API up an interval, and backoff.</summary>
public sealed class FailBackGateTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public void NeedsAFreshSignAndItsOwnApiUpForAFullInterval()
    {
        var clock = new FakeTimeProvider();
        var g = new FailBackGate(clock, Minute);
        g.OwnApi(true);
        g.Signed(true);
        Assert.False(g.Ready); // API up for less than an interval
        clock.Advance(Minute);
        g.Signed(true);
        Assert.True(g.Ready);
        g.Signed(false);
        Assert.False(g.Ready); // the last round trip failed
        g.Signed(true);
        g.OwnApi(false);
        g.OwnApi(true);
        Assert.False(g.Ready); // the API was down: the interval starts again
        clock.Advance(Minute * 3);
        Assert.False(g.Ready); // the sign round trip is no longer fresh
    }

    [Fact]
    public void BacksOffExponentiallyAfterAFailBackThatDidNotReachEveryHub()
    {
        var clock = new FakeTimeProvider();
        var g = new FailBackGate(clock, Minute);
        g.OwnApi(true);
        clock.Advance(Minute);
        g.Signed(true);
        g.Attempted(reachedAll: false);
        Assert.False(g.Ready);
        Assert.Equal(Minute * 2, g.Backoff);
        clock.Advance(Minute);
        g.Signed(true);
        Assert.True(g.Ready);
        g.Attempted(reachedAll: false);
        clock.Advance(Minute);
        g.Signed(true);
        Assert.False(g.Ready); // now two minutes
        clock.Advance(Minute);
        g.Signed(true);
        Assert.True(g.Ready);
        g.Attempted(reachedAll: true);
        Assert.Equal(Minute, g.Backoff);
    }
}
