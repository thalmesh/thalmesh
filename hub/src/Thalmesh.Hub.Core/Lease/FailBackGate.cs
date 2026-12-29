namespace Thalmesh.Hub.Lease;

/// <summary>
/// When a more preferred hub may take the role back (contract 3.3): only after a fresh lease.sign round trip with its
/// own agent and with its own hub API answering for one full interval, and not during the exponential backoff that
/// follows a fail-back that did not reach every answering hub (or could not be signed).
/// </summary>
public sealed class FailBackGate
{
    private readonly TimeProvider clock;
    private readonly TimeSpan interval;
    private long? ownUpSince;
    private long? lastSignOk;
    private long backoffUntil;
    private TimeSpan backoff;

    /// <summary>Creates a gate for a loop that looks every interval.</summary>
    public FailBackGate(TimeProvider clock, TimeSpan interval)
    {
        this.clock = clock;
        this.interval = interval;
        backoff = interval;
        backoffUntil = clock.GetTimestamp();
    }

    /// <summary>The current backoff after a failed fail-back (doubles each time, up to 64 intervals).</summary>
    public TimeSpan Backoff => backoff;

    /// <summary>True when a fail-back may be tried now.</summary>
    public bool Ready =>
        ownUpSince is { } up && clock.GetElapsedTime(up) >= interval
        && lastSignOk is { } ok && clock.GetElapsedTime(ok) <= interval * 2
        && clock.GetTimestamp() >= backoffUntil;

    /// <summary>Records whether this hub's own hub API answered in this look.</summary>
    public void OwnApi(bool up) => ownUpSince = up ? ownUpSince ?? clock.GetTimestamp() : null;

    /// <summary>Records a lease.sign round trip with the agent.</summary>
    public void Signed(bool ok) => lastSignOk = ok ? clock.GetTimestamp() : null;

    /// <summary>Records a fail-back attempt: reaching every answering hub resets the backoff, anything else doubles it.</summary>
    public void Attempted(bool reachedAll)
    {
        if (reachedAll)
        {
            backoff = interval;
            return;
        }

        backoffUntil = clock.GetTimestamp() + (long)(backoff.TotalSeconds * clock.TimestampFrequency);
        backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, interval.Ticks * 64));
    }
}
