using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;
using DeviceKind = Thalmesh.Messaging.V1.DeviceKind;

namespace Thalmesh.Hub.Records;

/// <summary>NodeRecord rules: signed by a valid admin only, key not revoked, and a shape the hub can render.</summary>
internal static class NodeRules
{
    /// <summary>The role of a scope's hubs, the only nodes that may carry a peer user (contract 3.3).</summary>
    public const string HubRole = "hub";

    /// <summary>
    /// The put checks of a NodeRecord, on the record alone (contract 3.3): scope, identity key and key id, the N2
    /// fields, an nkey that is not a user in another scope of this hub, and a signature by a stored admin key. Revoked
    /// keys and admins, conflicts and claims are decided at evaluation.
    /// </summary>
    public static VerifyResult Verify(SignedRecord s, RosterState state, string scope, RecordVerifier v)
    {
        var r = NodeRecord.Parser.ParseFrom(s.Record);
        if (r.Scope != scope || !P256.IsPoint(r.IdentityPublicKey.Span) || !r.KeyId.Span.SequenceEqual(P256.KeyId(r.IdentityPublicKey.Span)))
        {
            return VerifyResult.No("scope, identity key or key id is not valid");
        }

        var shape = Shape(r);
        if (shape is not null)
        {
            return VerifyResult.No(shape);
        }

        if (r.NatsUser.Length > 0 && v.UsedElsewhere(r.NatsUser))
        {
            return VerifyResult.No("nats_user is already a user elsewhere on this hub");
        }

        if (r.PeerNatsUser.Length > 0 && v.UsedElsewhere(r.PeerNatsUser))
        {
            return VerifyResult.No("peer_nats_user is already a user elsewhere on this hub");
        }

        return v.SignerRefusal(s, state, nodeKey: false) is { } refusal
            ? VerifyResult.No(refusal)
            : VerifyResult.Yes("node." + r.NodeId);
    }

    // SPEC N2: a node or app has a mailbox and a NATS user; an admin-kind node has no mailbox and an optional user.
    private static string? Shape(NodeRecord r)
    {
        if (!Tokens.IsToken(r.NodeId) || !r.RolesAllowed.All(Tokens.IsToken))
        {
            return "node id or a role is not valid";
        }

        // N2: a peer user only on a node with the hub role, a valid nkey, never the node's own NATS user.
        if (r.PeerNatsUser.Length > 0
            && (!r.RolesAllowed.Contains(HubRole) || !Tokens.IsNatsUser(r.PeerNatsUser) || r.PeerNatsUser == r.NatsUser))
        {
            return "peer_nats_user is not valid for this node";
        }

        return r.Kind switch
        {
            DeviceKind.Node or DeviceKind.App when Tokens.IsMailbox(r.Mailbox) && Tokens.IsNatsUser(r.NatsUser) => null,
            DeviceKind.Admin when r.Mailbox.Length == 0 && (r.NatsUser.Length == 0 || Tokens.IsNatsUser(r.NatsUser)) => null,
            _ => "kind, mailbox or nats_user is not valid",
        };
    }
}
