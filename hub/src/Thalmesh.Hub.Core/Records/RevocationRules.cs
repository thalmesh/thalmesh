using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The put checks of a RevocationRecord, on the record alone (contract 3.3): scope, a 16-byte key id that is not the
/// root's, token patterns of node_id, mailbox and nats_user, and a signature by the root or a stored admin key. Whether
/// it counts (V1) and whether its fields match the revoked key's NodeRecord (V4) is decided at evaluation. Stored per
/// revoked key and signer, so no revocation ever supersedes another.
/// </summary>
internal static class RevocationRules
{
    public static VerifyResult Verify(SignedRecord s, RosterState state, string scope, RecordVerifier v)
    {
        var r = RevocationRecord.Parser.ParseFrom(s.Record);
        var id = RosterState.Hex(r.KeyId);
        if (r.Scope != scope || r.KeyId.Length != 16 || id == v.RootKeyId)
        {
            return VerifyResult.No("scope or key id is not valid (the root key cannot be revoked)");
        }

        if ((r.NodeId.Length > 0 && !Tokens.IsToken(r.NodeId))
            || (r.Mailbox.Length > 0 && !Tokens.IsMailbox(r.Mailbox))
            || (r.NatsUser.Length > 0 && !Tokens.IsNatsUser(r.NatsUser)))
        {
            return VerifyResult.No("node id, mailbox or nats_user is malformed");
        }

        var signer = RosterState.Hex(s.Signature.KeyId);
        var refusal = signer == v.RootKeyId
            ? (v.SignedByRoot(s) ? null : Refusals.BadSignature)
            : v.SignerRefusal(s, state, nodeKey: false);
        if (refusal is not null)
        {
            return VerifyResult.No(refusal);
        }

        // revoked.<key>.<signer>.<record hash>: every distinct revocation of a key by a signer stays (3.3).
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(s.Record.Span).AsSpan(0, 16));
        return VerifyResult.Yes($"revoked.{id}.{signer}.{hash}");
    }
}
