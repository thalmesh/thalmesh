using NATS.Client.Core;

namespace Thalmesh.Agent.Host;

/// <summary>
/// A stop (SIGTERM, SIGINT) while the agent is still starting, for example waiting for its first connection to the
/// node server or loading its roster, is a normal way to end: one Info line and exit code 0, not an unhandled
/// exception. A NATS failure after the stop counts as the stop: the node server often stops at the same moment.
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
        catch (Exception e) when (ct.IsCancellationRequested && e is (OperationCanceledException or NatsException))
        {
            await log.WriteLineAsync("thalmesh-agent: stopped before it had started; exiting." + (e is NatsException ? " Last failure: " + e.Message : string.Empty));
            return default;
        }
    }
}
