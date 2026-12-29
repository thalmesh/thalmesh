namespace Thalmesh.Agent.Nats.Node;

/// <summary>Everything the node's own nats-server config is rendered from (contracts 3.1).</summary>
public sealed record NodeServerSettings
{
    /// <summary>The node id; the server is named node-&lt;id&gt; with JetStream domain n-&lt;id&gt;.</summary>
    public required string Node { get; init; }

    /// <summary>Client listener, loopback only: "127.0.0.1:&lt;port&gt;".</summary>
    public required string Listen { get; init; }

    /// <summary>Monitoring listener, loopback only; the fail-back monitor reads /leafz there.</summary>
    public required string Monitor { get; init; }

    /// <summary>Where the server writes its pid, for reloads.</summary>
    public required string PidFile { get; init; }

    /// <summary>JetStream store folder.</summary>
    public required string StoreDir { get; init; }

    /// <summary>The agent's own nkey user in LOCAL (all of LOCAL).</summary>
    public required string AgentNKey { get; init; }

    /// <summary>The agent's nkey user in AGENT, the account of its buckets; the only user there (contracts 2.1).</summary>
    public required string AgentStateNKey { get; init; }

    /// <summary>Local client programs, each limited to the LOCAL API.</summary>
    public IReadOnlyList<LocalClientUser> Clients { get; init; } = [];

    /// <summary>The scopes this node is enrolled in.</summary>
    public required IReadOnlyList<NodeScopeLink> Scopes { get; init; }
}
