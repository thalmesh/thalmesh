using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

internal sealed partial class LoaderState
{
    /// <summary>Rules N1-N3 per record, then N4 across records.</summary>
    internal void NodePass()
    {
        var ok = new List<ParsedRecord>();
        foreach (var p in Of(RecordType.Node))
        {
            var n = (NodeRecord)p.Message;
            KeyId.TryFromBytes(n.KeyId.Span, out var id);
            if (!Roster.AdminKeys.TryGetValue(p.Signer, out var admin) || !p.SignedBy(admin.PublicKey))
            {
                Reject(p, "N1", "not signed by a valid admin");
            }
            else if (!RecordFields.NodeFieldsOk(n))
            {
                Reject(p, "N2", "bad fields");
            }
            else if (Roster.IsRevoked(id))
            {
                Reject(p, "N3", "identity key revoked");
            }
            else
            {
                ok.Add(p);
            }
        }

        foreach (var p in ResolveNodes(ok))
        {
            Roster.AddNode((NodeRecord)p.Message);
        }
    }

    /// <summary>
    /// Rule N4. For one node id the latest enrolled_at wins (a re-enrolment); a tie between different
    /// records rejects them all. A key id, mailbox or NATS user claimed by two node ids rejects both claims.
    /// </summary>
    private List<ParsedRecord> ResolveNodes(List<ParsedRecord> ok)
    {
        var latest = new Dictionary<string, List<ParsedRecord>>();
        foreach (var p in ok)
        {
            var n = (NodeRecord)p.Message;
            if (!latest.TryGetValue(n.NodeId, out var cur) || cur.Count == 0)
            {
                latest[n.NodeId] = [p];
                continue;
            }

            var curAt = ((NodeRecord)cur[0].Message).EnrolledAtUnixMs;
            if (n.EnrolledAtUnixMs > curAt)
            {
                cur.ForEach(old => Reject(old, "N4", $"superseded by a later enrolment of {n.NodeId}"));
                latest[n.NodeId] = [p];
            }
            else if (n.EnrolledAtUnixMs == curAt)
            {
                if (!cur[0].Signed.Record.Span.SequenceEqual(p.Signed.Record.Span))
                {
                    cur.Add(p);
                }
            }
            else
            {
                Reject(p, "N4", $"superseded by a later enrolment of {n.NodeId}");
            }
        }

        var single = new List<ParsedRecord>();
        foreach (var group in latest.Values)
        {
            if (group.Count > 1)
            {
                group.ForEach(p => Reject(p, "N4", $"two different records enrol {((NodeRecord)p.Message).NodeId} at the same time"));
            }
            else
            {
                single.Add(group[0]);
            }
        }

        return DropSharedClaims(single);
    }

    /// <summary>Rejects nodes that share a key id, inbox or NATS user with another node id or an admin.</summary>
    private List<ParsedRecord> DropSharedClaims(List<ParsedRecord> nodes)
    {
        var count = new Dictionary<string, int>();
        foreach (var p in nodes)
        {
            foreach (var claim in Claims((NodeRecord)p.Message))
            {
                count[claim] = count.GetValueOrDefault(claim) + 1;
            }
        }

        // A valid admin's NATS user is taken too: a node claiming it is rejected, the admin stays.
        foreach (var user in Roster.AdminNatsUsers())
        {
            count["u:" + user] = count.GetValueOrDefault("u:" + user) + 1;
        }

        // Every root-signed admin key id in hex (revoked or not) names an inbox: a node's mailbox or a peer
        // hub's node id equal to it is taken.
        foreach (var id in Roster.KnownAdminKeys.Keys)
        {
            var inbox = "i:" + Convert.ToHexStringLower(id.Span);
            count[inbox] = count.GetValueOrDefault(inbox) + 1;
        }

        var output = new List<ParsedRecord>();
        foreach (var p in nodes)
        {
            if (Claims((NodeRecord)p.Message).Any(c => count[c] > 1))
            {
                Reject(p, "N4", "key, inbox or NATS user shared with another node or admin");
            }
            else
            {
                output.Add(p);
            }
        }

        return output;
    }

    /// <summary>
    /// What a node claims (N4), each once: its key, its inboxes (its mailbox, and for a hub with a peer user its
    /// node id: both name _INBOX_ prefixes, like an admin key id in hex) and its NATS users (one namespace).
    /// </summary>
    private static List<string> Claims(NodeRecord n)
    {
        var claims = new List<string> { "k:" + Convert.ToHexStringLower(n.KeyId.Span) };
        if (n.Mailbox.Length > 0)
        {
            claims.Add("i:" + n.Mailbox);
        }

        if (n.PeerNatsUser.Length > 0 && n.NodeId != n.Mailbox)
        {
            claims.Add("i:" + n.NodeId);
        }

        if (n.NatsUser.Length > 0)
        {
            claims.Add("u:" + n.NatsUser);
        }

        if (n.PeerNatsUser.Length > 0 && n.PeerNatsUser != n.NatsUser)
        {
            claims.Add("u:" + n.PeerNatsUser);
        }

        return claims;
    }
}
