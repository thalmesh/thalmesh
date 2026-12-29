using Thalmesh.Agent.Nats;

namespace Thalmesh.Agent.Tests.Nats;

/// <summary>No dead loops (contracts 2.1): a failing or ending loop is logged and runs again; only cancellation ends it.</summary>
public sealed class LoopSupervisorTests
{
    [Fact]
    public async Task AFailingLoop_IsLoggedAndRunsAgain()
    {
        var log = new ListLog();
        var supervisor = new LoopSupervisor(log, TimeProvider.System);
        using var cts = new CancellationTokenSource();
        var runs = 0;
        var task = supervisor.KeepAsync(
            "pull",
            _ =>
            {
                if (++runs == 3)
                {
                    cts.Cancel();
                    return Task.CompletedTask;
                }

                throw new TimeoutException("kv");
            },
            cts.Token);

        await task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(3, runs);
        Assert.Equal(2, supervisor.Failures["pull"]);
        Assert.All(log.Lines, l => Assert.StartsWith("pull", l, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALoopThatEndsByItself_IsStartedAgain()
    {
        var supervisor = new LoopSupervisor(new ListLog(), TimeProvider.System);
        using var cts = new CancellationTokenSource();
        var runs = 0;
        await supervisor.KeepAsync("bridge", _ => ++runs == 2 ? Cancel(cts) : Task.CompletedTask, cts.Token).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(2, runs);
        Assert.Equal(1, supervisor.Failures["bridge"]);
    }

    [Fact]
    public async Task APeriodicLoop_KeepsGoingAfterAFailure()
    {
        var supervisor = new LoopSupervisor(new ListLog(), TimeProvider.System);
        using var cts = new CancellationTokenSource();
        var runs = 0;
        await supervisor.EveryAsync(
            "outbox pass",
            TimeSpan.FromMilliseconds(10),
            _ =>
            {
                runs++;
                return runs switch
                {
                    2 => throw new IOException("store"),
                    4 => Cancel(cts),
                    _ => Task.CompletedTask,
                };
            },
            cts.Token).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(4, runs);
        Assert.Equal(1, supervisor.Failures["outbox pass"]);
    }

    [Fact]
    public async Task Failures_IsACopy()
    {
        var supervisor = new LoopSupervisor(new ListLog(), TimeProvider.System);
        using var cts = new CancellationTokenSource();
        var runs = 0;
        var task = supervisor.KeepAsync("x", _ => ++runs >= 3 ? Cancel(cts) : throw new IOException("x"), cts.Token);
        var snapshot = supervisor.Failures;
        await task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(1, snapshot["x"]);
        Assert.Equal(2, supervisor.Failures["x"]);
    }

    private static Task Cancel(CancellationTokenSource cts)
    {
        cts.Cancel();
        return Task.CompletedTask;
    }

    internal sealed class ListLog : IAgentLog
    {
        public List<string> Lines { get; } = [];

        public void LoopFailed(string loop, Exception error, TimeSpan retryIn) => Lines.Add(loop + ": " + error.Message);

        public void Recovered(string loop) => Lines.Add(loop + ": recovered");

        public void Refused(string what) => Lines.Add("refused: " + what);

        public void Info(string what) => Lines.Add("info: " + what);
    }
}
