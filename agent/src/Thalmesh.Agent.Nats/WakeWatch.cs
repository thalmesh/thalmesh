namespace Thalmesh.Agent.Nats;

/// <summary>
/// Notices that this machine slept: timers stand still during sleep and the wall clock does not, so a short wait that
/// took much longer on the wall clock means a sleep (or a suspended process, or a clock set forward; acting on those
/// is harmless). Seen at most one Every after the wake, on every OS, without power notifications.
/// </summary>
public sealed class WakeWatch(TimeProvider clock, Action woke)
{
    /// <summary>How often the clock is looked at.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How much longer than Every a wait must have taken to count as a sleep.</summary>
    public TimeSpan Gap { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Watches until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (true)
        {
            var before = clock.GetUtcNow();
            await Task.Delay(Every, clock, ct);
            if (clock.GetUtcNow() - before > Every + Gap)
            {
                woke();
            }
        }
    }
}
