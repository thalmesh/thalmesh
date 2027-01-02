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

    /// <summary>
    /// Whether the puller reports the hubs it hears (<see cref="HeardAsync"/>); the gap wait then stands still
    /// while a scope has none.
    /// </summary>
    public bool TracksLink { get; set; }

    /// <summary>A hub of scope answered a pull. Called before its messages are handled.</summary>
    public async Task HeardAsync(string scope, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            if (!heard.TryGetValue(scope, out var last) || now - last > LinkLapseMs)
            {
                foreach (var lane in laneStates.Values.Where(l => l.Scope == scope))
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

    private bool Linked(string scope, long now) =>
        !TracksLink || (heard.TryGetValue(scope, out var last) && Math.Abs(now - last) <= LinkLapseMs);
}
