namespace Thalmesh.Agent.Outbox;

/// <summary>Where a sent envelope is; mirrors thalmesh.local.v1.EnvelopePhase (same values).</summary>
public enum DeliveryPhase
{
    /// <summary>Not set.</summary>
    Unspecified = 0,

    /// <summary>Filed in OUTBOX, no hub has stored it yet.</summary>
    Queued = 1,

    /// <summary>A hub's MAIL stream stored it; not yet acked end to end.</summary>
    Published = 2,

    /// <summary>The addressee filed it and acked it.</summary>
    Acked = 3,

    /// <summary>Its deadline passed before an ack.</summary>
    Expired = 4,

    /// <summary>Given up: a final publish error or a revoked addressee.</summary>
    Dropped = 5,

    /// <summary>No record of it here.</summary>
    Unknown = 6,
}
