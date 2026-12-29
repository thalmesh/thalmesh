using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

internal sealed partial class LoaderState
{
    /// <summary>Rules E1-E3; keeps each node's newest key.</summary>
    internal void EpochPass()
    {
        foreach (var p in Of(RecordType.EpochKey))
        {
            var e = (EpochKeyRecord)p.Message;
            if (!Roster.TryGetNode(e.NodeId, out var node)
                || node.KeyId != p.Signer
                || !p.SignedBy(node.PublicKey))
            {
                Reject(p, "E1", $"not signed by the identity key of a valid node \"{e.NodeId}\"");
            }
            else if (!RecordFields.EpochKeyOk(e))
            {
                Reject(p, "E2", "public key or epoch_key_id invalid");
            }
            else if (e.CreatedAtUnixMs <= 0 || e.CreatedAtUnixMs > nowMs + RosterLoader.SkewMs)
            {
                Reject(p, "E3", "created_at is not positive or is in the future");
            }
            else
            {
                Roster.OfferEpochKey(e);
            }
        }
    }
}
