using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// Signs this hub node's LeaseRecords with its identity key. Only the node agent holds that key; the hub service asks
/// it with local.v1.ctl.lease.sign (contract 3.3) and never reads a key file.
/// </summary>
public interface ILeaseSigner
{
    /// <summary>A SignedRecord of type LEASE for the role at the epoch, holder = this node.</summary>
    Task<SignedRecord> SignAsync(string role, ulong epoch, CancellationToken ct = default);
}
