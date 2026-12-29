namespace Thalmesh.Agent.Host;

/// <summary>
/// Retries the agent's first connection to its node server, which may not be up yet (it is a service of its own and
/// starts at the same time): 1 s, then doubled per failure up to 30 s, until it works or the agent stops. Without this
/// the agent would exit and be restarted every 10 s, with a stack trace each time.
/// </summary>
public static class ConnectRetry
{
    /// <summary>The longest wait between two tries.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs attempt until it returns; each retryable failure is reported with the wait before the next try. Any other
    /// failure (a missing or bad seed file) is thrown at once, as before.
    /// </summary>
    public static async Task<T> UntilConnectedAsync<T>(Func<CancellationToken, Task<T>> attempt, Func<Exception, bool> retryable, TimeProvider time, Action<Exception, TimeSpan> failed, CancellationToken ct)
    {
        var wait = TimeSpan.FromSeconds(1);
        while (true)
        {
            try
            {
                return await attempt(ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && retryable(e))
            {
                failed(e, wait);
            }

            await Task.Delay(wait, time, ct);
            wait = wait * 2 < MaxWait ? wait * 2 : MaxWait;
        }
    }
}
