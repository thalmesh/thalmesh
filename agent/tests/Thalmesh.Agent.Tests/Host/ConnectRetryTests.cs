using Thalmesh.Agent.Host;
using Thalmesh.Agent.Tests.Service;

namespace Thalmesh.Agent.Tests.Host;

/// <summary>The first connection to the node server waits for it, with backoff capped at 30 s, instead of exiting.</summary>
public sealed class ConnectRetryTests
{
    [Fact]
    public async Task AServerThatComesLate_IsWaitedFor_WithBackoffCappedAt30Seconds()
    {
        var time = new InstantTime();
        var waits = new List<TimeSpan>();
        var tries = 0;

        var result = await ConnectRetry.UntilConnectedAsync(
            _ => ++tries < 9 ? throw new TimeoutException("connection refused") : Task.FromResult("connected"),
            e => e is TimeoutException,
            time,
            (_, wait) => waits.Add(wait),
            CancellationToken.None);

        Assert.Equal("connected", result);
        Assert.Equal([1, 2, 4, 8, 16, 30, 30, 30], waits.Select(w => w.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(121), time.Waited);
    }

    [Fact]
    public async Task AFailureThatIsNotRetryable_IsThrownAtOnce()
    {
        var tries = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => ConnectRetry.UntilConnectedAsync<string>(
            _ => ++tries > 0 ? throw new InvalidDataException("seed file is empty") : Task.FromResult("x"),
            e => e is TimeoutException,
            new InstantTime(),
            (_, _) => { },
            CancellationToken.None));
        Assert.Equal(1, tries);
    }

    [Fact]
    public async Task AStop_EndsTheWait()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConnectRetry.UntilConnectedAsync<string>(
            ct => throw new OperationCanceledException(ct),
            _ => true,
            TimeProvider.System,
            (_, _) => { },
            stop.Token));
    }
}
