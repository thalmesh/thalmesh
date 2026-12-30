using Thalmesh.Agent.Identity;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// One verified scope roster in the shape the agent uses. Everything comes from records that verified against the
/// scope's pinned root and are not revoked. The holder of a role comes from the leases this node has seen.
/// claimsKnown: the roster holds everything a hub returned since the agent started, so a missing claim means none.
/// </summary>
internal sealed class IdentityScopeRoster(ScopeRoster roster, string self, bool claimsKnown, Func<ScopeRoster, string, string?>? roleHolder) : IScopeRoster
{
    public string Scope => roster.Scope;

    public string Self => self;

    public IReadOnlyList<string> Hubs => [.. roster.Hubs().Select(h => h.Record.NodeId)];

    public IReadOnlyList<RosterNode> Nodes => [.. roster.Nodes().Select(ToNode)];

    public IReadOnlyList<RosterClaim>? Claims => claimsKnown && roster.ScopeRecord is not null
        ? [.. roster.Claims().Select(c => new RosterClaim(c.HostNode, c.SchedulerRole, c.Epoch, c.Conflict))]
        : null;

    public RosterNode? Node(string id) => roster.TryGetNode(id, out var node) ? ToNode(node) : null;

    public bool IsRevoked(string identityKeyId) =>
        KeyId.TryFromBytes(Convert.FromHexString(identityKeyId), out var key) && roster.IsRevoked(key);

    public RosterNode? ByMailbox(string mailbox) => roster.Nodes().Where(n => n.Record.Mailbox == mailbox).Select(ToNode).FirstOrDefault();

    public EpochPublicKey? CurrentEpochKey(string nodeId) =>
        roster.TryGetCurrentEpochKey(nodeId, out var key)
            ? new EpochPublicKey(roster.Scope, key.NodeId, key.EpochKeyId.Span.ToArray(), key.PublicKey, key.CreatedAtUnixMs)
            : null;

    public RosterNode? RoleHolder(string role) => roleHolder?.Invoke(roster, role) is { } id ? Node(id) : null;

    private static RosterNode ToNode(NodeView node) =>
        new(node.Record.NodeId, node.Record.Mailbox, node.Record.Kind == DeviceKind.App, [.. node.Record.RolesAllowed], node.KeyId.ToString());
}
