using NATS.Client.Core;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Host;

/// <summary>Wires the role leases of every scope into the agent: the lookup loop, lease.get and role.hold.</summary>
public static class RoleLeaseBinding
{
    private static readonly TimeSpan HubTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Loads the stored leases and adds the loops and handlers; call before RunAsync. role.hold is served for the roles
    /// in grants, those that some local client was given, and only once permissionsInForce completed.
    /// </summary>
    public static async Task AttachAsync(
        AgentRuntime runtime,
        string node,
        IReadOnlyDictionary<string, INatsConnection> connections,
        IdentityParts id,
        LeaseBook book,
        IEnumerable<RoleGrant> grants,
        Func<CancellationToken, Task> permissionsInForce,
        TimeProvider clock,
        CancellationToken ct)
    {
        var leases = new Dictionary<string, ScopeLeases>(StringComparer.Ordinal);
        foreach (var scope in id.Keys.Keys)
        {
            if (id.Rosters.Verified(scope) is { } roster)
            {
                await book.LoadAsync(roster, ct);
            }

            var own = new ScopeLeases(scope, new HubLeaseClient(connections[scope], scope, HubTimeout), book, id.Rosters);
            leases[scope] = own;
            runtime.AddLoop("role leases " + scope, ScopeLeases.RefreshEvery, own.RefreshAsync);
        }

        runtime.AddLocalHandler(new LeaseGetService(leases).Handler);
        foreach (var (scope, role) in grants.Distinct())
        {
            var holder = new RoleHolder(leases[scope], id.Keys[scope], scope, node, role, clock);
            runtime.AddLocalHandler(new RoleHoldService(scope, role, holder, permissionsInForce).Handler);
        }
    }
}
