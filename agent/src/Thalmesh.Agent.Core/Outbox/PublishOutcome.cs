namespace Thalmesh.Agent.Outbox;

/// <summary>What one publish of an envelope to its mailbox subject came to.</summary>
public enum PublishOutcome
{
    /// <summary>A hub's MAIL stream stored it (or already had it).</summary>
    Stored,

    /// <summary>Not stored now (no hub reachable, timeout); retried with backoff.</summary>
    Failed,

    /// <summary>Can never be stored (refused as malformed or not permitted); the entry is dropped.</summary>
    Final,
}
