namespace Thalmesh.Agent.Receive;

/// <summary>The ids waiting to be acked to one node, and since when the oldest waits.</summary>
internal sealed record AckBatch(DateTimeOffset Since)
{
    public HashSet<string> Ids { get; } = new(StringComparer.Ordinal);
}
