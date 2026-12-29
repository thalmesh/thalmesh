namespace Thalmesh.Agent.Outbox;

/// <summary>Timing of the outbox, as in the contracts (3.4) and v1.</summary>
public sealed record OutboxOptions
{
    /// <summary>The first resend of an unacked envelope comes after this long; the interval then doubles.</summary>
    public TimeSpan ResendAfter { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The longest resend interval.</summary>
    public TimeSpan ResendCap { get; init; } = TimeSpan.FromHours(6);

    /// <summary>Kicked resends (restart, reconnect, sign of life) go one per this interval.</summary>
    public TimeSpan KickEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>First retry wait after a failed publish; doubles per try.</summary>
    public TimeSpan BackoffBase { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Longest retry wait after failed publishes.</summary>
    public TimeSpan BackoffCap { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Lifetime of a Once request that names no earlier expiry.</summary>
    public TimeSpan OnceLifetime { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Default and longest lifetime of any envelope.</summary>
    public TimeSpan MaxLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>The wait before try n+1 after n failed publishes (n from 1).</summary>
    public TimeSpan Backoff(int failedTries) => Doubled(BackoffBase, failedTries - 1, BackoffCap);

    /// <summary>The wait after a send before the next resend, given the resends so far.</summary>
    public TimeSpan ResendInterval(int resends) => Doubled(ResendAfter, resends, ResendCap);

    private static TimeSpan Doubled(TimeSpan start, int doublings, TimeSpan cap)
    {
        var wait = start;
        for (var i = 0; i < doublings && wait < cap; i++)
        {
            wait *= 2;
        }

        return wait < cap ? wait : cap;
    }
}
