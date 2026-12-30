using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Which of two leases of one role stands when two hubs held different ones (contract 3.3). Both must verify, and
/// both be over or neither: a void lease loses to one that stands, and one that is over to one that is not, before this
/// is asked. It uses no clock and no arrival order.
/// </summary>
public static class LeaseOrder
{
    /// <summary>
    /// True when candidate replaces current: the higher epoch, then for one holder the later renewal, then the holder
    /// whose node id sorts first. The renewal time never decides between two holders: both renew, so the role would go
    /// back and forth.
    /// </summary>
    public static bool Replaces(LeaseRecord candidate, LeaseRecord current)
    {
        if (candidate.Epoch != current.Epoch)
        {
            return candidate.Epoch > current.Epoch;
        }

        return candidate.HolderNode == current.HolderNode
            ? candidate.RenewedAtUnixMs > current.RenewedAtUnixMs
            : string.CompareOrdinal(candidate.HolderNode, current.HolderNode) < 0;
    }
}
