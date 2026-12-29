namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// One scope on the node server: the agent's nkey user in the scope account, the hub leaf URLs in the ScopeRecord's
/// order, the node's own nkey seed for the leaf (contracts 1.2), and the CA file for hubs that are not on loopback.
/// </summary>
public sealed record NodeScopeLink(string Scope, string AgentNKey, IReadOnlyList<string> HubLeafUrls, string LeafSeed, string? CaFile = null);
