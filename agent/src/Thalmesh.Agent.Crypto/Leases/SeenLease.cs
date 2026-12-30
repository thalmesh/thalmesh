using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>A lease that verified against the roster when it was read, with the key that signed it.</summary>
public sealed record SeenLease(string Role, string Holder, ulong Epoch, long RenewedAtMs, KeyId Signer, SignedRecord Record)
{
    /// <summary>
    /// True while the holder is a valid node with the key that signed the lease and may hold the role. A lease is void
    /// at once when its holder is revoked, enrolled again with another key, or loses the role (contracts 1.8).
    /// </summary>
    public bool Stands(ScopeRoster roster) =>
        roster.TryGetNode(Holder, out var node) && node.KeyId == Signer && node.Record.RolesAllowed.Contains(Role);
}
