namespace Thalmesh.Agent.Receive;

/// <summary>One ordered lane's floor and its last recorded skips, in the LANES bucket.</summary>
public sealed record LaneRecord
{
    /// <summary>Highest seq delivered or skipped.</summary>
    public ulong Floor { get; init; }

    /// <summary>The most recent skipped runs, "from-to", newest last (at most 64 kept).</summary>
    public List<string> Skips { get; init; } = [];
}
