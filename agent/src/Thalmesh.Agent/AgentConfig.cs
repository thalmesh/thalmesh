namespace Thalmesh.Agent.Host;

/// <summary>
/// The agent's config file (JSON). Paths default under StateDir, as contracts 1.2 and 2.1 lay them out. Optional
/// members are settable, not init-only: the JSON source generator would set a missing init-only member to null.
/// </summary>
public sealed record AgentConfig
{
    /// <summary>This node's id.</summary>
    public required string Node { get; init; }

    /// <summary>The agent's state folder (keys, server config, JetStream store).</summary>
    public required string StateDir { get; init; }

    /// <summary>Node server client listener (loopback).</summary>
    public string Listen { get; set; } = "127.0.0.1:4222";

    /// <summary>Node server monitoring listener (loopback).</summary>
    public string Monitor { get; set; } = "127.0.0.1:8222";

    /// <summary>The agent's seed in LOCAL; default &lt;state&gt;/local/agent.nk.</summary>
    public string? AgentSeedFile { get; init; }

    /// <summary>The agent's seed in AGENT; default &lt;state&gt;/agent/agent.nk.</summary>
    public string? AgentStateSeedFile { get; init; }

    /// <summary>Local client programs.</summary>
    public List<ClientConfig> Clients { get; set; } = [];

    /// <summary>The scopes this node is enrolled in; empty means: read them from &lt;state&gt;/scopes/*.json.</summary>
    public List<ScopeConfig> Scopes { get; set; } = [];

    /// <summary>A path under the state folder.</summary>
    public string Under(params string[] parts) => Path.Combine([StateDir, .. parts]);
}
