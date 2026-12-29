using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>
/// Signs LeaseRecords for one node of one scope and nothing else (contracts 3.3): what the node agent answers
/// <c>local.v1.ctl.lease.sign</c> with, and what the hub's ILeaseSigner calls through it. It signs only
/// RECORD_TYPE_LEASE, only with its own scope and node id as holder, only for a role the node's valid NodeRecord
/// allows and an epoch of at least 1, and sets <c>renewed_at_unix_ms</c> from its own clock, strictly rising per
/// role. Who may ask (the local user <c>hub</c>) is the
/// agent's check. Mirrors Go's roster.LeaseSigner.
/// </summary>
public sealed class LeaseSigner(IIdentitySigner signer, string scope, string nodeId, Func<long> nowUnixMs)
{
    // Role -> the last renewed_at signed, in memory only: a restarted agent starts again from its clock.
    private readonly Dictionary<string, long> lastByRole = [];
    private const long SkewMs = 2 * 60 * 1000;
    private readonly Lock gate = new();

    /// <summary>
    /// Checks <paramref name="request"/> against the scope's current roster and returns the signed record. Only
    /// scope, role, holder_node and epoch are taken from the request.
    /// </summary>
    public SignedRecord Sign(LeaseRecord request, ScopeRoster roster)
    {
        if (request.Scope != scope || roster.Scope != scope)
        {
            throw new LeaseRefusedException(LeaseRefusal.OtherScope);
        }

        if (request.HolderNode != nodeId)
        {
            throw new LeaseRefusedException(LeaseRefusal.OtherHolder);
        }

        if (!roster.TryGetNode(nodeId, out var self) || self.KeyId != signer.PublicKey.KeyId)
        {
            throw new LeaseRefusedException(LeaseRefusal.NotEnrolled);
        }

        if (!TokenRules.IsValidRole(request.Role) || !self.Record.RolesAllowed.Contains(request.Role))
        {
            throw new LeaseRefusedException(LeaseRefusal.RoleNotAllowed);
        }

        if (request.Epoch < 1)
        {
            throw new LeaseRefusedException(LeaseRefusal.BadEpoch);
        }

        // Held across sign and verify: the last time advances only for a lease that is handed out, and two
        // renewals of one role never share a time.
        lock (gate)
        {
            var at = RenewedAt(request.Role);
            var lease = new LeaseRecord
            {
                Scope = scope,
                Role = request.Role,
                HolderNode = nodeId,
                Epoch = request.Epoch,
                RenewedAtUnixMs = at,
            };
            var signed = RosterRecords.Sign(signer, RecordType.Lease, lease);
            if (!roster.TryVerifyLease(signed, out _))
            {
                throw new InvalidOperationException("a lease this signer made does not verify");
            }

            lastByRole[request.Role] = at;
            return signed;
        }
    }

    /// <summary>
    /// max(now, last+1) for the role, so a clock that steps back does not make a renewal look stale; refused once
    /// that is more than 2 minutes ahead of the clock, which the hubs would refuse. Sign records it once the lease
    /// is signed and verified; the caller holds the gate.
    /// </summary>
    private long RenewedAt(string role)
    {
        var now = nowUnixMs();
        if (now <= 0 || now > long.MaxValue - SkewMs)
        {
            throw new LeaseRefusedException(LeaseRefusal.BadClock);
        }

        var at = now;
        if (lastByRole.TryGetValue(role, out var last) && last >= now)
        {
            at = last + 1;
        }

        if (at > now + SkewMs)
        {
            throw new LeaseRefusedException(LeaseRefusal.TooFarAhead);
        }

        return at;
    }
}
