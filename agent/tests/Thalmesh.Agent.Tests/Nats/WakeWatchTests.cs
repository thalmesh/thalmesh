using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Nats;

namespace Thalmesh.Agent.Tests.Nats;

/// <summary>A wait that took much longer on the wall clock is a sleep; a slow tick is not.</summary>
public sealed class WakeWatchTests
{
    [Fact]
    public async Task ALongWait_IsReportedOncePerSleep()
    {
        var clock = new FakeTimeProvider();
        var wakes = 0;
        using var cts = new CancellationTokenSource();
        var run = new WakeWatch(clock, () => wakes++).RunAsync(cts.Token);

        clock.Advance(TimeSpan.FromSeconds(2));
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(0, wakes);
        clock.Advance(TimeSpan.FromHours(8));
        Assert.Equal(1, wakes);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, wakes);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, wakes);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }
}
