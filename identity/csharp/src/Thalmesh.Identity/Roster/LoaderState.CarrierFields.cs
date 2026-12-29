using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>
/// V4's view of the node records that carry a key, built once per key and admin set in a load, so checking a
/// revocation is a lookup however many records carry its key.
/// </summary>
internal sealed partial class LoaderState
{
    private Dictionary<KeyId, AdminKey>? carrierAdmins;
    private Dictionary<KeyId, HashSet<(string NodeId, string Mailbox, string NatsUser)>?> carrierFields = [];

    /// <summary>
    /// Null when no node record signed by one of <paramref name="admins"/> carries the key. Otherwise each such record's
    /// (node_id, mailbox, nats_user) with every subset of the three fields kept and the others empty: a revocation's
    /// own three fields are in the set exactly when each field it sets equals that field of one such record.
    /// </summary>
    private HashSet<(string NodeId, string Mailbox, string NatsUser)>? CarrierFields(KeyId id, Dictionary<KeyId, AdminKey> admins)
    {
        if (!ReferenceEquals(carrierAdmins, admins))
        {
            carrierAdmins = admins;
            carrierFields = [];
        }

        if (carrierFields.TryGetValue(id, out var cached))
        {
            return cached;
        }

        HashSet<(string, string, string)>? fields = null;
        foreach (var p in NodesWithKey(id))
        {
            var node = (NodeRecord)p.Message;
            if (!admins.TryGetValue(p.Signer, out var signer) || !p.SignedBy(signer.PublicKey))
            {
                continue;
            }

            fields ??= [];
            for (var mask = 0; mask < 8; mask++)
            {
                fields.Add((
                    (mask & 1) != 0 ? node.NodeId : string.Empty,
                    (mask & 2) != 0 ? node.Mailbox : string.Empty,
                    (mask & 4) != 0 ? node.NatsUser : string.Empty));
            }
        }

        carrierFields[id] = fields;
        return fields;
    }
}
