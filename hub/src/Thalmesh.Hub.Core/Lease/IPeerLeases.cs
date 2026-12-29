using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// The scope's hubs as the hub role's lease loop sees them: this hub and every peer it can reach. How peers are
/// reached: this hub through its own server, the others over wss with this hub's peer user (contract 3.3).
/// </summary>
public interface IPeerLeases
{
    /// <summary>The verified hub-role leases the reachable hubs report (at most one per hub), and who answered.</summary>
    Task<PeerLeaseSnapshot> GetAsync(CancellationToken ct = default);

    /// <summary>Submits a signed lease to every reachable hub; returns how many answered and accepted it.</summary>
    Task<PutTally> PutAsync(SignedRecord lease, CancellationToken ct = default);
}
