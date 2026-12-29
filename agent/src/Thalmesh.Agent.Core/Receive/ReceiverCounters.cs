namespace Thalmesh.Agent.Receive;

/// <summary>Running totals of the receiver since start.</summary>
public sealed class ReceiverCounters
{
    /// <summary>Envelopes filed.</summary>
    public long Filed { get; set; }

    /// <summary>Duplicates acked again.</summary>
    public long Duplicates { get; set; }

    /// <summary>Acks applied to the outbox.</summary>
    public long Acks { get; set; }

    /// <summary>Bodies handed to LOCAL_IN.</summary>
    public long Delivered { get; set; }

    /// <summary>Filed and acked, but of a kind this node does not know (rule 10).</summary>
    public long UnknownKinds { get; set; }

    /// <summary>Seqs given up after the gap wait.</summary>
    public long Skipped { get; set; }

    /// <summary>Drops by reason.</summary>
    public Dictionary<string, long> Dropped { get; } = new(StringComparer.Ordinal);

    /// <summary>Counts a drop.</summary>
    public void Drop(string reason) => Dropped[reason] = Dropped.GetValueOrDefault(reason) + 1;
}
