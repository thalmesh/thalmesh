using Thalmesh.Agent.Host;

namespace Thalmesh.Agent.Tests.Host;

/// <summary>A stop while the agent is still starting ends it cleanly: one Info line, no exception.</summary>
public sealed class StopDuringStartTests
{
    [Fact]
    public async Task AStopDuringTheFirstConnectWait_ReturnsNothingWithOneInfoLine()
    {
        using var stop = new CancellationTokenSource();
        var log = new StringWriter();

        var result = await StopDuringStart.RunAsync<string>(
            async () =>
            {
                await stop.CancelAsync();
                throw new OperationCanceledException(stop.Token);
            },
            stop.Token,
            log);

        Assert.Null(result);
        Assert.Single(log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("   at ", log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancellationWithoutAStop_IsNotSwallowed()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => StopDuringStart.RunAsync<string>(
            () => throw new OperationCanceledException(),
            CancellationToken.None,
            new StringWriter()));
    }

    [Fact]
    public async Task WithoutAStop_TheResultPassesThrough()
    {
        Assert.Equal("up", await StopDuringStart.RunAsync(() => Task.FromResult("up"), CancellationToken.None, new StringWriter()));
    }
}
