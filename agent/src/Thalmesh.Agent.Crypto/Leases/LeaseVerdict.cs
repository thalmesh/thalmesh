using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>Who holds a role: the state and, for HELD and EXPIRED, the lease. Epoch is the highest one that counts.</summary>
public sealed record LeaseVerdict(RoleLeaseState State, SeenLease? Lease, ulong Epoch)
{
    /// <summary>Nobody can say.</summary>
    public static LeaseVerdict Unknown { get; } = new(RoleLeaseState.Unknown, null, 0);

    /// <summary>The node that holds the role now, or null.</summary>
    public string? Holder => State == RoleLeaseState.Held ? Lease!.Holder : null;
}
