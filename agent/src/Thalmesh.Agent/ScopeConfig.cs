namespace Thalmesh.Agent.Host;

/// <summary>One scope in the agent's config file. Seed paths default to keys/&lt;scope&gt;/ under the state folder.</summary>
public sealed record ScopeConfig
{
    /// <summary>The scope id.</summary>
    public required string Scope { get; init; }

    /// <summary>This node's mailbox id in the scope.</summary>
    public required string Mailbox { get; init; }

    /// <summary>Hub leaf URLs in the ScopeRecord's order.</summary>
    public required List<string> HubLeafUrls { get; init; }

    /// <summary>Hub node ids in the same order (their JetStream domains are hub-&lt;id&gt;).</summary>
    public required List<string> Hubs { get; init; }

    /// <summary>The scope root's public key (SEC1, hex as pairing writes it, or base64): the scope's pinned trust anchor.</summary>
    public string? RootPublicKey { get; init; }

    /// <summary>CA file for hubs that are not on loopback.</summary>
    public string? CaFile { get; init; }

    /// <summary>The node's leaf nkey seed (contracts 1.2: keys/&lt;scope&gt;/nats.nk).</summary>
    public string? LeafSeedFile { get; init; }

    /// <summary>The agent's local user in the scope account.</summary>
    public string? AgentSeedFile { get; init; }
}
