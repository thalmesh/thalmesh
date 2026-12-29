using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

internal sealed partial class LoaderState
{
    /// <summary>
    /// Rules V1-V4 (SPEC.md 2.1) and then A3:
    /// root revocations always count, and the root itself cannot be revoked; a revocation of an admin key
    /// by an admin the root has not revoked counts and is never undone, so two admins revoking each other
    /// are both out; any other admin-signed revocation counts only if its signer is a valid admin after
    /// those two steps (a since-revoked admin's revocations are ignored, like everything else it signed).
    /// </summary>
    internal void RevocationPass(Dictionary<KeyId, AdminKey> candidates)
    {
        var checkedRevocations = new List<CheckedRevocation>();
        foreach (var p in Of(RecordType.Revocation))
        {
            if (TryCheckRevocation(p, candidates, out var revocation))
            {
                checkedRevocations.Add(revocation);
            }
        }

        var rootRevoked = checkedRevocations.Where(r => r.ByRoot).Select(r => r.Target).ToHashSet();
        var revokedAdmins = checkedRevocations
            .Where(r => candidates.ContainsKey(r.Target) && (r.ByRoot || !rootRevoked.Contains(r.ByAdmin)))
            .Select(r => r.Target)
            .ToHashSet();
        var chosen = new Dictionary<KeyId, CheckedRevocation>();
        foreach (var r in checkedRevocations)
        {
            var counts = r.ByRoot
                || (candidates.ContainsKey(r.Target) && !rootRevoked.Contains(r.ByAdmin))
                || !revokedAdmins.Contains(r.ByAdmin);
            if (!counts)
            {
                Reject(r.Parsed, "V1", "signed by an admin that is revoked");
            }
            else if (!chosen.TryGetValue(r.Target, out var current) || Better(r, current))
            {
                chosen[r.Target] = r;
                Roster.RevokedKeys[r.Target] = r.Record;
            }
        }

        foreach (var (id, admin) in candidates)
        {
            if (Roster.IsRevoked(id))
            {
                RejectAdmin(admin);
            }
        }
    }

    /// <summary>
    /// Applies V1-V4 to one record: signed by the root or by a root-signed admin (V1), a 16-byte key id
    /// (V2) that is not the root's (V3), and NATS user and mailbox fields that match their token patterns
    /// and the revoked key's node record where one is present (V4).
    /// </summary>
    private bool TryCheckRevocation(ParsedRecord p, Dictionary<KeyId, AdminKey> candidates, out CheckedRevocation revocation)
    {
        revocation = null!;
        var record = (RevocationRecord)p.Message;
        var byRoot = p.SignedBy(root.PublicKey);
        var byAdmin = default(KeyId);
        if (!byRoot)
        {
            if (!candidates.TryGetValue(p.Signer, out var signer) || !p.SignedBy(signer.PublicKey))
            {
                Reject(p, "V1", "not signed by the root or an admin");
                return false;
            }

            byAdmin = p.Signer;
        }

        if (!KeyId.TryFromBytes(record.KeyId.Span, out var id))
        {
            Reject(p, "V2", "key_id is not 16 bytes");
            return false;
        }

        if (id == root.PublicKey.KeyId)
        {
            Reject(p, "V3", "the scope root cannot be revoked");
            return false;
        }

        if (!RevocationFieldsOk(record, id, fieldAdmins))
        {
            Reject(p, "V4", "nats_user, mailbox or node_id do not match the revoked node");
            return false;
        }

        revocation = new CheckedRevocation(p, record, id, byRoot, byAdmin);
        return true;
    }

    /// <summary>
    /// Non-empty nats_user and mailbox match their token patterns, and when a node record signed by a
    /// root-signed admin carries the revoked key, node_id, nats_user and mailbox equal one such record's
    /// (empty fields are allowed: they name nothing).
    /// </summary>
    private bool RevocationFieldsOk(RevocationRecord record, KeyId id, Dictionary<KeyId, AdminKey> admins)
    {
        if ((record.NatsUser.Length > 0 && !TokenRules.IsValidNatsUser(record.NatsUser))
            || (record.Mailbox.Length > 0 && !TokenRules.IsValidMailbox(record.Mailbox)))
        {
            return false;
        }

        var fields = CarrierFields(id, admins);
        return fields is null || fields.Contains((record.NodeId, record.Mailbox, record.NatsUser));
    }

    /// <summary>
    /// Picks among valid revocations of one key, the same way in every reader: a root-signed one first, then
    /// the one with more of node_id, nats_user and mailbox set, then the smaller record bytes.
    /// </summary>
    private static bool Better(CheckedRevocation a, CheckedRevocation b)
    {
        if (a.ByRoot != b.ByRoot)
        {
            return a.ByRoot;
        }

        var (fa, fb) = (SetFields(a.Record), SetFields(b.Record));
        if (fa != fb)
        {
            return fa > fb;
        }

        return a.Parsed.Signed.Record.Span.SequenceCompareTo(b.Parsed.Signed.Record.Span) < 0;
    }

    private static int SetFields(RevocationRecord record)
    {
        return new[] { record.NodeId, record.NatsUser, record.Mailbox }.Count(f => f.Length > 0);
    }

    // The node records carrying a key id, indexed once per load so V4 is a lookup, not a scan per revocation.
    private IReadOnlyList<ParsedRecord> NodesWithKey(KeyId id)
    {
        if (nodesByKey is null)
        {
            nodesByKey = [];
            foreach (var p in Of(RecordType.Node))
            {
                if (KeyId.TryFromBytes(((NodeRecord)p.Message).KeyId.Span, out var key))
                {
                    (nodesByKey.TryGetValue(key, out var list) ? list : nodesByKey[key] = []).Add(p);
                }
            }
        }

        return nodesByKey.TryGetValue(id, out var found) ? found : [];
    }
}
