namespace Thalmesh.Agent.Nats;

/// <summary>
/// Keeps an agent loop alive (contracts 2.1, no dead loops): a failure is logged and the loop runs again after a
/// backoff of 1 s doubling to 30 s; a loop that ends by itself is restarted the same way. Only cancellation ends it.
/// </summary>
public sealed class LoopSupervisor(IAgentLog log, TimeProvider clock)
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, int> failures = [];

    /// <summary>A copy of the failures seen per loop since start (loops run on other threads).</summary>
    public IReadOnlyDictionary<string, int> Failures
    {
        get
        {
            lock (failures)
            {
                return new Dictionary<string, int>(failures);
            }
        }
    }

    /// <summary>Runs body every interval (one iteration per call) until cancelled.</summary>
    public Task EveryAsync(string name, TimeSpan interval, Func<CancellationToken, Task> body, CancellationToken ct) =>
        KeepAsync(
            name,
            async token =>
            {
                while (true)
                {
                    await body(token);
                    await Task.Delay(interval, clock, token);
                }
            },
            ct);

    /// <summary>Runs a long-lived body (a subscription, a pull loop) and starts it again whenever it ends or fails.</summary>
    public async Task KeepAsync(string name, Func<CancellationToken, Task> body, CancellationToken ct)
    {
        var wait = FirstWait;
        while (!ct.IsCancellationRequested)
        {
            var started = clock.GetUtcNow();
            try
            {
                await body(ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                Fail(name, new InvalidOperationException("loop ended"), wait);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                Fail(name, e, wait);
            }

            try
            {
                await Task.Delay(wait, clock, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // A loop that ran well for a while starts its backoff over.
            wait = clock.GetUtcNow() - started > 2 * MaxWait ? FirstWait : (wait * 2 < MaxWait ? wait * 2 : MaxWait);
        }
    }

    private void Fail(string name, Exception e, TimeSpan wait)
    {
        lock (failures)
        {
            failures[name] = failures.GetValueOrDefault(name) + 1;
        }

        log.LoopFailed(name, e, wait);
    }
}
