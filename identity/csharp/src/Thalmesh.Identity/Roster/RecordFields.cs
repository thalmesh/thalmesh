using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>Checks of a record's own fields (rules A2, N2, E2 and C2).</summary>
internal static class RecordFields
{
    /// <summary>Parses a SEC1 key and checks it against its claimed key id.</summary>
    internal static bool TrySigningKey(ReadOnlySpan<byte> pub, ReadOnlySpan<byte> keyId, out IdentityPublicKey key)
    {
        if (!IdentityPublicKey.TryParse(pub, out key))
        {
            return false;
        }

        return KeyId.TryFromBytes(keyId, out var id) && id == key.KeyId;
    }

    /// <summary>Rule N2.</summary>
    internal static bool NodeFieldsOk(NodeRecord node)
    {
        if (!TokenRules.IsValidNodeId(node.NodeId)
            || !TrySigningKey(node.IdentityPublicKey.Span, node.KeyId.Span, out _)
            || !node.RolesAllowed.All(TokenRules.IsValidRole)
            || !PeerUserOk(node))
        {
            return false;
        }

        return node.Kind switch
        {
            DeviceKind.Node or DeviceKind.App =>
                TokenRules.IsValidMailbox(node.Mailbox) && TokenRules.IsValidNatsUser(node.NatsUser),
            DeviceKind.Admin =>
                node.Mailbox.Length == 0 && (node.NatsUser.Length == 0 || TokenRules.IsValidNatsUser(node.NatsUser)),
            _ => false,
        };
    }

    /// <summary>Rule C2.</summary>
    internal static bool ClaimFieldsOk(SchedulerClaim claim)
    {
        return TokenRules.IsValidNodeId(claim.HostNodeId)
            && (claim.SchedulerRole.Length == 0 || TokenRules.IsValidRole(claim.SchedulerRole))
            && claim.Epoch > 0;
    }

    /// <summary>
    /// The N2 part for peer_nats_user (contracts 3.3): empty, or a NATS user nkey on a node whose roles include
    /// <see cref="HubRole"/> and not its own nats_user. Uniqueness across every NATS user is N4's.
    /// </summary>
    internal static bool PeerUserOk(NodeRecord node)
    {
        var peer = node.PeerNatsUser;
        return peer.Length == 0
            || (TokenRules.IsValidNatsUser(peer) && peer != node.NatsUser && node.RolesAllowed.Contains(HubRole));
    }

    /// <summary>The role a node needs to carry a peer_nats_user.</summary>
    internal const string HubRole = "hub";

    /// <summary>Rule E2: a valid P-256 public key whose id matches.</summary>
    internal static bool EpochKeyOk(EpochKeyRecord record)
    {
        if (!P256.IsValidPoint(record.PublicKey.Span))
        {
            return false;
        }

        return KeyId.ForEpochKey(record.PublicKey.Span).Span.SequenceEqual(record.EpochKeyId.Span);
    }
}
