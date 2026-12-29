using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

internal sealed partial class LoaderState
{
    /// <summary>
    /// Rules A1 and A2. A2 refuses an admin record for the root's own key (it would let the root sign node
    /// records) and a nats_user that is not a user nkey. Of several records for one key the same one is kept
    /// everywhere (the later issued_at, then more of label and nats_user set, then the smaller bytes); the
    /// others are listed under A2. Two admin keys with the same nats_user are both refused (A2); an admin the
    /// root has revoked does not count here. Returns every root-signed admin key, the
    /// candidates; A3 (not revoked) is applied after the revocation pass.
    /// </summary>
    internal Dictionary<KeyId, AdminKey> AdminPass()
    {
        var best = new Dictionary<KeyId, ParsedRecord>();
        foreach (var p in Of(RecordType.Admin))
        {
            var a = (AdminRecord)p.Message;
            if (!p.SignedBy(root.PublicKey))
            {
                Reject(p, "A1", "not signed by the scope root");
            }
            else if (!RecordFields.TrySigningKey(a.AdminPublicKey.Span, a.KeyId.Span, out var key))
            {
                Reject(p, "A2", "admin key or key_id invalid");
            }
            else if (key.KeyId == root.PublicKey.KeyId)
            {
                Reject(p, "A2", "the scope root cannot also be an admin");
            }
            else if (a.NatsUser.Length > 0 && !TokenRules.IsValidNatsUser(a.NatsUser))
            {
                Reject(p, "A2", "nats_user is not a user nkey");
            }
            else
            {
                Keep(best, key.KeyId, p);
            }
        }

        return UniqueAdminUsers(best);
    }

    private void Keep(Dictionary<KeyId, ParsedRecord> best, KeyId id, ParsedRecord p)
    {
        const string reason = "another record for the same admin key is kept";
        if (!best.TryGetValue(id, out var current))
        {
            best[id] = p;
        }
        else if (BetterAdmin(p, current))
        {
            Reject(current, "A2", reason);
            best[id] = p;
        }
        else
        {
            Reject(p, "A2", reason);
        }
    }

    private static bool BetterAdmin(ParsedRecord a, ParsedRecord b)
    {
        var ia = ((AdminRecord)a.Message).IssuedAtUnixMs;
        var ib = ((AdminRecord)b.Message).IssuedAtUnixMs;
        if (ia != ib)
        {
            return ia > ib;
        }

        var fa = AdminFields(a);
        var fb = AdminFields(b);
        return fa != fb ? fa > fb : a.Signed.Record.Span.SequenceCompareTo(b.Signed.Record.Span) < 0;
    }

    private static int AdminFields(ParsedRecord p)
    {
        var a = (AdminRecord)p.Message;
        return (a.Label.Length > 0 ? 1 : 0) + (a.NatsUser.Length > 0 ? 1 : 0);
    }

    /// <summary>Refuses (A2) every admin whose nats_user another admin also claims, and returns the rest.
    /// Admins the root has revoked do not count and are not refused for sharing.</summary>
    private Dictionary<KeyId, AdminKey> UniqueAdminUsers(Dictionary<KeyId, ParsedRecord> best)
    {
        var rootRevoked = RootRevokedKeys(best);
        var count = new Dictionary<string, int>();
        foreach (var (id, p) in best)
        {
            var user = ((AdminRecord)p.Message).NatsUser;
            if (user.Length > 0 && !rootRevoked.Contains(id))
            {
                count[user] = count.GetValueOrDefault(user) + 1;
            }
        }

        var candidates = new Dictionary<KeyId, AdminKey>();
        foreach (var (id, p) in best)
        {
            var a = (AdminRecord)p.Message;
            if (a.NatsUser.Length > 0 && !rootRevoked.Contains(id) && count[a.NatsUser] > 1)
            {
                Reject(p, "A2", "nats_user shared with another admin");
                continue;
            }

            RecordFields.TrySigningKey(a.AdminPublicKey.Span, a.KeyId.Span, out var key);
            candidates[id] = new AdminKey(a, key);
        }

        return candidates;
    }

    /// <summary>
    /// Key ids of counting root revocations (contracts 1.4): signed by the root and passing V2-V4 (a 16-byte key
    /// id that is not the root's, fields matching their patterns and the revoked node's record). V4 compares
    /// against node records signed by the admins in <paramref name="best"/>.
    /// </summary>
    private HashSet<KeyId> RootRevokedKeys(Dictionary<KeyId, ParsedRecord> best)
    {
        var admins = new Dictionary<KeyId, AdminKey>();
        foreach (var (id, p) in best)
        {
            var a = (AdminRecord)p.Message;
            RecordFields.TrySigningKey(a.AdminPublicKey.Span, a.KeyId.Span, out var key);
            admins[id] = new AdminKey(a, key);
        }

        // The revocation pass checks V4 against the same admin set.
        fieldAdmins = admins;
        var revoked = new HashSet<KeyId>();
        foreach (var p in Of(RecordType.Revocation))
        {
            var record = (RevocationRecord)p.Message;
            if (p.SignedBy(root.PublicKey)
                && KeyId.TryFromBytes(record.KeyId.Span, out var id)
                && id != root.PublicKey.KeyId
                && RevocationFieldsOk(record, id, admins))
            {
                revoked.Add(id);
            }
        }

        return revoked;
    }

    internal void RejectAdmin(AdminKey admin)
    {
        foreach (var p in Of(RecordType.Admin))
        {
            if (ReferenceEquals(p.Message, admin.Record))
            {
                Reject(p, "A3", "admin key revoked");
            }
        }
    }
}
