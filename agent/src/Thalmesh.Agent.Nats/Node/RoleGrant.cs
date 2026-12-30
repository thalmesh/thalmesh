namespace Thalmesh.Agent.Nats.Node;

/// <summary>A role of a scope that a local client may take for this node.</summary>
public sealed record RoleGrant(string Scope, string Role);
