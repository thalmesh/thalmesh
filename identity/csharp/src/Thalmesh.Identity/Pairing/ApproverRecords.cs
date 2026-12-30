using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Pairing;

/// <summary>What the approver signs and hands over after the human confirmed the SAS.</summary>
public static class ApproverRecords
{
    /// <summary>Signs the NodeRecord for a confirmed request.</summary>
    public static SignedRecord NodeRecord(IIdentitySigner admin, JoinRequest request, Grant grant)
    {
        var key = IdentityPublicKey.Parse(request.IdentityPublicKey.Span);
        var record = new NodeRecord
        {
            Scope = request.Scope,
            NodeId = request.NodeId,
            Kind = request.Kind,
            IdentityPublicKey = request.IdentityPublicKey,
            KeyId = ByteString.CopyFrom(key.KeyId.Span),
            Mailbox = request.Mailbox,
            NatsUser = request.NatsUser,
            PeerNatsUser = grant.PeerNatsUser,
            EnrolledAtUnixMs = grant.EnrolledAtUnixMs,
        };
        record.RolesAllowed.Add(grant.RolesAllowed);
        record.HubLeafUrls.Add(grant.HubLeafUrls);
        record.AppWebsocketUrls.Add(grant.AppWebSocketUrls);
        return RosterRecords.Sign(admin, RecordType.Node, record);
    }

    /// <summary>
    /// Assembles the JoinBundle and signs it with the approving admin, the key the challenge named.
    /// <paramref name="records"/> must hold the scope record, the admin records that make the node and hub
    /// records valid (the approving admin's among them), and the hub node records; they are sorted into
    /// their fields by type. <paramref name="hubCaPem"/>, when given, is the hub CA in PEM; it is signed with the
    /// rest of the bundle and must hold only CA certificates (<see cref="ArgumentException"/> otherwise). The signature covers the whole serialized bundle, so nothing in it can be
    /// swapped, added or rolled back on the way (SPEC.md section 5).
    /// </summary>
    public static SignedJoinBundle Bundle(
        IIdentitySigner admin,
        IdentityPublicKey root,
        SignedRecord node,
        IEnumerable<SignedRecord> records,
        string caHint,
        ReadOnlyMemory<byte> hubCaPem = default)
    {
        if (!hubCaPem.IsEmpty)
        {
            HubCaPem.Check(hubCaPem.Span);
        }

        var bundle = new JoinBundle
        {
            NodeRecord = node,
            RootPublicKey = ByteString.CopyFrom(root.ToBytes()),
            CaCertPathHint = caHint,
            HubCaPem = ByteString.CopyFrom(hubCaPem.Span),
        };
        foreach (var record in records)
        {
            switch (record.Type)
            {
                case RecordType.Scope:
                    bundle.ScopeRecord = record;
                    break;
                case RecordType.Admin:
                    bundle.AdminRecords.Add(record);
                    break;
                case RecordType.Node:
                    bundle.HubRecords.Add(record);
                    break;
            }
        }

        var raw = bundle.ToByteArray();
        return new SignedJoinBundle
        {
            Bundle = ByteString.CopyFrom(raw),
            Signature = new Signature
            {
                Algorithm = SignatureAlgorithm.EcdsaP256Sha256,
                KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span),
                Value = ByteString.CopyFrom(SignatureForm.SignNormalized(admin, PairingCode.BundleContext, raw)),
            },
        };
    }

    /// <summary>
    /// The approver's check of a confirmed request against its own roster: the scope must be the roster's;
    /// the node id must not be enrolled yet unless <paramref name="reEnrol"/> is set (and then with a new
    /// key); and the identity key, mailbox and NATS user must not be revoked or held by another node, because
    /// two nodes sharing a claim are both rejected (N4) and a copied claim would evict the node holding it.
    /// For a re-enrolment it returns the existing node, whose identity key the approver revokes in the same
    /// operation (<see cref="ReEnrolRevocation"/>); otherwise null. Throws <see cref="PairingException"/>,
    /// with <see cref="PairingException.Refusal"/> set for a refusal.
    /// </summary>
    public static NodeView? CheckRequest(ScopeRoster roster, JoinRequest request, bool reEnrol)
    {
        if (request.Scope != roster.Scope)
        {
            throw Refused(RequestRefusal.OtherScope, "request is for another scope");
        }

        if (!IdentityPublicKey.TryParse(request.IdentityPublicKey.Span, out var key))
        {
            throw new PairingException("identity key is not a P-256 point");
        }

        var exists = roster.TryGetNode(request.NodeId, out var old);
        if (exists && !reEnrol)
        {
            throw Refused(RequestRefusal.NodeExists, "node id already enrolled; re-enrolment not asked for");
        }

        if (exists && old.KeyId == key.KeyId)
        {
            throw Refused(RequestRefusal.SameKey, "re-enrolment with the key already enrolled");
        }

        if (ClaimTaken(roster, request, key.KeyId))
        {
            throw Refused(RequestRefusal.ClaimTaken, "identity key, mailbox or NATS user already enrolled elsewhere or revoked");
        }

        return exists ? old : null;
    }

    private static PairingException Refused(RequestRefusal refusal, string message) => new(message, refusal);

    /// <summary>
    /// True when another node holds the key, mailbox or NATS user of the request (as its NATS user or peer user),
    /// an admin holds the NATS user, the mailbox or node id is in another node's or an admin's inbox namespace,
    /// or a revocation names one of them.
    /// </summary>
    private static bool ClaimTaken(ScopeRoster roster, JoinRequest request, KeyId id)
    {
        if (roster.IsRevoked(id))
        {
            return true;
        }

        foreach (var n in roster.Nodes())
        {
            if (n.Record.NodeId != request.NodeId
                && (n.KeyId == id
                    || n.Record.NatsUser == request.NatsUser
                    || n.Record.PeerNatsUser == request.NatsUser
                    || InboxClash(n.Record, request)))
            {
                return true;
            }
        }

        // Mailboxes, admin key ids in hex and peer hubs' node ids are one inbox namespace (N4); the joiner may
        // become a hub, so its node id counts too.
        if (roster.InboxOfAdmin(request.Mailbox) || roster.InboxOfAdmin(request.NodeId))
        {
            return true;
        }

        // NATS users, peer users and admin users share one namespace (N4).
        if (roster.AdminNatsUsers().Contains(request.NatsUser))
        {
            return true;
        }

        return roster.Revocations().Any(rv => rv.Mailbox == request.Mailbox || rv.NatsUser == request.NatsUser);
    }

    /// <summary>The request's mailbox or node id names an inbox node n holds (its mailbox, or its node id when it is a hub with a peer user).</summary>
    private static bool InboxClash(NodeRecord n, JoinRequest request)
    {
        var held = n.PeerNatsUser.Length > 0 ? new[] { n.Mailbox, n.NodeId } : [n.Mailbox];
        return held.Contains(request.Mailbox) || held.Contains(request.NodeId);
    }

    /// <summary>Revokes the identity key of a node being re-enrolled, and names its NATS user and mailbox, for the check of new devices.</summary>
    public static SignedRecord ReEnrolRevocation(IIdentitySigner admin, NodeView old, long atUnixMs)
    {
        return RosterRecords.Sign(admin, RecordType.Revocation, new RevocationRecord
        {
            Scope = old.Record.Scope,
            KeyId = ByteString.CopyFrom(old.KeyId.Span),
            NodeId = old.Record.NodeId,
            Reason = RevocationReason.Retired,
            RevokedAtUnixMs = atUnixMs,
            NatsUser = old.Record.NatsUser,
            Mailbox = old.Record.Mailbox,
        });
    }
}
