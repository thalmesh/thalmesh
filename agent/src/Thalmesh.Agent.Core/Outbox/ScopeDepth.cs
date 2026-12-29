namespace Thalmesh.Agent.Outbox;

/// <summary>Pending entries of one scope and the enqueue time of the oldest (unix ms).</summary>
public sealed record ScopeDepth(int Pending, long OldestEnqueuedAtMs, int Retrying);
