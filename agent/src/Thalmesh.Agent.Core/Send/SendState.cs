namespace Thalmesh.Agent.Send;

/// <summary>Mirrors thalmesh.local.v1.SendState (same values).</summary>
public enum SendState
{
    /// <summary>Not set.</summary>
    Unspecified = 0,

    /// <summary>Filed durably in OUTBOX.</summary>
    Queued = 1,

    /// <summary>Not filed; nothing will be sent.</summary>
    Rejected = 2,
}
