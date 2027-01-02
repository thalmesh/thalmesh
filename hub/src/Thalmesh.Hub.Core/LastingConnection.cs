using NATS.Client.Core;

namespace Thalmesh.Hub;

/// <summary>A connection the hub service holds for as long as it runs: to its own server, the agent or a peer.</summary>
public static class LastingConnection
{
    // The same refusal is said again only after this long, not on every try.
    private static readonly TimeSpan SayAgain = TimeSpan.FromMinutes(5);

    /// <summary>A connection that never gives up reconnecting; what the server says against it goes to log.</summary>
    public static NatsConnection Create(NatsOpts options, string what, Action<string> log)
    {
        // Left alone, the client stops for good when a login is refused twice in the same way.
        var connection = new NatsConnection(options with { MaxReconnectRetry = -1, IgnoreAuthErrorAbort = true });
        var sync = new object();
        string? said = null;
        var saidAt = 0L;
        connection.ServerError += (_, e) =>
        {
            lock (sync)
            {
                if (said != e.Error || TimeProvider.System.GetElapsedTime(saidAt) >= SayAgain)
                {
                    (said, saidAt) = (e.Error, TimeProvider.System.GetTimestamp());
                    log($"{what}: the server refused: {e.Error}; trying again");
                }
            }

            return ValueTask.CompletedTask;
        };
        connection.ConnectionOpened += (_, _) =>
        {
            lock (sync)
            {
                if (said is not null)
                {
                    said = null;
                    log($"{what}: connected again");
                }
            }

            return ValueTask.CompletedTask;
        };
        return connection;
    }
}
