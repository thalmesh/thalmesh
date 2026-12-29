namespace Thalmesh.Agent.Host;

/// <summary>
/// A stop (SIGTERM, SIGINT) while the agent is still starting, for example waiting for its first connection to the
/// node server, is a normal way to end: one Info line and exit code 0, not an unhandled exception.
/// </summary>
internal static class StopDuringStart
{
    /// <summary>Runs start; returns its result, or default after one Info line when ct was cancelled meanwhile.</summary>
    public static async Task<T?> RunAsync<T>(Func<Task<T>> start, CancellationToken ct, TextWriter log)
    {
        try
        {
            return await start();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await log.WriteLineAsync("thalmesh-agent: stopped before the node server connection was up; exiting.");
            return default;
        }
    }
}
