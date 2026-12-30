using NATS.Client.Core;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Nats;
using Thalmesh.Identity.Roster;

namespace Thalmesh.Agent.Host;

/// <summary>Wires the role leases of every scope into the agent: the lookup loop, lease.get and role.hold.</summary>
public static class RoleLeaseBinding
{
    private static readonly TimeSpan HubTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Loads the stored leases and adds the loops and handlers; call before RunAsync. role.hold is served only once
    /// permissionsInForce completed.
    /// </summary>
    public static async Task AttachAsync(
        AgentRuntime runtime,
        string node,
        IReadOnlyDictionary<string, INatsConnection> connections,
        IRosterSource source,
        IdentityParts id,
        LeaseBook book,
        Func<CancellationToken, Task> permissionsInForce,
        TimeProvider clock,
        CancellationToken ct)
    {
        var leases = new Dictionary<string, ScopeLeases>(StringComparer.Ordinal);
        var holders = new Dictionary<string, RoleHolder>(StringComparer.Ordinal);
        foreach (var (scope, keys) in id.Keys)
        {
            if (id.Rosters.Verified(scope) is { } roster)
            {
                await book.LoadAsync(roster, ct);
            }

            var own = new ScopeLeases(scope, new HubLeaseClient(connections[scope], scope, HubTimeout), book, id.Rosters, source);
            var signer = new LeaseSigner(keys.Signer, scope, node, () => clock.GetUtcNow().ToUnixTimeMilliseconds());
            leases[scope] = own;
            holders[scope] = new RoleHolder(own, signer, keys, scope, node);
            runtime.AddLoop("role leases " + scope, ScopeLeases.RefreshEvery, own.RefreshAsync);
        }

        runtime.AddLocalHandler(new LeaseGetService(leases).Handler);
        runtime.AddLocalHandler(new RoleHoldService(holders, permissionsInForce).Handler);
    }
}
