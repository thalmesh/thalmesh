namespace Thalmesh.Agent.Outbox;

/// <summary>Running totals since the agent started.</summary>
public sealed class OutboxCounters
{
    /// <summary>First sends that a hub stored.</summary>
    public long Sent { get; set; }

    /// <summary>Resends that a hub stored.</summary>
    public long Resent { get; set; }

    /// <summary>Failed publishes.</summary>
    public long Failed { get; set; }

    /// <summary>Entries removed by a valid end-to-end ack.</summary>
    public long Acked { get; set; }

    /// <summary>Acked ids that were not ours, or came from a node that may not ack them.</summary>
    public long AcksRefused { get; set; }

    /// <summary>Entries dropped at their deadline.</summary>
    public long Expired { get; set; }

    /// <summary>Resends triggered by a sign of life of the addressee.</summary>
    public long Kicked { get; set; }

    /// <summary>Entries dropped after a final publish error or because their addressee was revoked.</summary>
    public long Dropped { get; set; }

    /// <summary>A copy for a status snapshot.</summary>
    public OutboxCounters Copy() => (OutboxCounters)MemberwiseClone();
}
