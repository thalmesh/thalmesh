namespace Thalmesh.Agent.Outbox;

/// <summary>Says whether a node may ack an entry addressed to a role (it holds the role in that scope).</summary>
public interface IAckAuthority
{
    /// <summary>True when node holds role in scope.</summary>
    bool HoldsRole(string scope, string role, string node);
}
