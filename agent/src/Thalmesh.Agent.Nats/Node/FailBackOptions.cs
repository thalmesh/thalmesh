namespace Thalmesh.Agent.Nats.Node;

/// <summary>Timing of the fail-back monitor (spike values).</summary>
public sealed record FailBackOptions
{
    /// <summary>How often the leafs are checked.</summary>
    public TimeSpan CheckEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a scope must be off its preferred hub before an attempt; also the cool-down after a success.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the leaf must stay on the preferred hub before an attempt counts as a success.</summary>
    public TimeSpan MinStay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The longest wait between attempts after failures.</summary>
    public TimeSpan MaxCoolDown { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Polls of /leafz during an attempt before it is given up.</summary>
    public int AttemptPolls { get; init; } = 20;

    /// <summary>Wait between those polls.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The least time between two link-back reports of one scope, so a flapping leaf cannot clear the publish backoff
    /// on every flap.
    /// </summary>
    public TimeSpan LinkBackEvery { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The wait before the next attempt after this many failed attempts in a row: Settle doubled per failure.</summary>
    public TimeSpan CoolDown(int failures)
    {
        var wait = Settle;
        for (var i = 0; i < failures && wait < MaxCoolDown; i++)
        {
            wait *= 2;
        }

        return wait < MaxCoolDown ? wait : MaxCoolDown;
    }
}
