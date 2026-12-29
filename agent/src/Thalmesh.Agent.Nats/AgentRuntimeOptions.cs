namespace Thalmesh.Agent.Nats;

/// <summary>Settings of the agent's loops.</summary>
public sealed record AgentRuntimeOptions
{
    /// <summary>The scopes this node is enrolled in.</summary>
    public required IReadOnlyList<string> Scopes { get; init; }

    /// <summary>Interval of the outbox pass and the receiver tick.</summary>
    public TimeSpan PassEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Longest wait for a MAIL PubAck.</summary>
    public TimeSpan PublishTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>A hub's JetStream domain from its node id (contracts 3.1: hub-&lt;node id&gt;).</summary>
    public Func<string, string> HubDomain { get; init; } = hub => "hub-" + hub;
}
