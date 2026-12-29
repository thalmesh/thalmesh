using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Identity;

/// <summary>A node may ack mail for a role while it holds that role in the scope's roster.</summary>
public sealed class RosterAckAuthority(IRosters rosters) : IAckAuthority
{
    /// <inheritdoc/>
    public bool HoldsRole(string scope, string role, string node) => rosters.For(scope)?.RoleHolder(role)?.Id == node;
}
