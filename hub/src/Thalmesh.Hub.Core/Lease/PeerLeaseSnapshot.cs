namespace Thalmesh.Hub.Lease;

/// <summary>One look at the scope's hubs: the leases they report (verified, or void with their epoch), and which hubs answered at all.</summary>
public sealed record PeerLeaseSnapshot(IReadOnlyList<LeaseView> Views, IReadOnlySet<string> Reachable);
