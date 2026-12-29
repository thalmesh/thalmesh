namespace Thalmesh.Agent.Outbox;

/// <summary>A snapshot of the outbox for status output; Retrying lists entries in publish backoff.</summary>
public sealed record OutboxStatus(
    int Total,
    int Unsent,
    int AwaitingAck,
    IReadOnlyList<string> Retrying,
    IReadOnlyList<string> Bad,
    IReadOnlyDictionary<string, ScopeDepth> Scopes,
    OutboxCounters Counters);
