namespace Thalmesh.Agent.Receive;

/// <summary>
/// The gap wait of <see cref="MailReceiver"/> counts only while this node is awake and hears a hub of the scope. A
/// pause in hearing one (a sleep, a lost link) starts every wait of the scope anew, so the missing mail can still
/// arrive.
/// </summary>
public sealed partial class MailReceiver
{
    // Longer than a pull round with a few hubs away (MailboxPuller gives each answer 5 s).
    private const long LinkLapseMs = 30_000;

    private readonly Dictionary<string, long> heard = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> restartedAt = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the puller reports the hubs it hears (<see cref="HeardAsync"/>). A gap is then given up only when a
    /// hub has just answered, never by the tick alone.
    /// </summary>
    public bool TracksLink { get; set; }

    /// <summary>
    /// A hub of scope answered. Called before its messages are handled, and with drained once it has no more for
    /// us: only then are the gaps whose wait is over given up.
    /// </summary>
    public async Task HeardAsync(string scope, bool drained = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            var lanes = laneStates.Values.Where(l => l.Scope == scope);
            if (drained)
            {
                foreach (var lane in lanes.Where(l => l.Waiting.Count > 0))
                {
                    lane.Release(lane.Tracker.Tick(now));
                }
            }
            else if (!heard.TryGetValue(scope, out var last) || Math.Abs(now - last) > LinkLapseMs)
            {
                restartedAt[scope] = now;
                foreach (var lane in lanes)
                {
                    lane.Restart(now);
                }
            }

            heard[scope] = now;
        }
        finally
        {
            gate.Release();
        }
    }
}
