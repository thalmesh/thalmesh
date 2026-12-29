using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>How a hub-role lease from a hub's reply is seen: valid, void (with its epoch) or ignored.</summary>
public static class PeerLeaseView
{
    /// <summary>
    /// A lease that verifies is valid. One whose holder no longer verifies (revoked, re-enrolled, the role dropped) but
    /// that a stored NodeRecord of that holder signed is void and keeps its epoch, so the next put takes over with
    /// epoch + 1 (contract 3.3). Anything else (undecodable, another scope or role, a signature no stored record
    /// carries) is ignored.
    /// </summary>
    public static LeaseView? From(byte[] reply, RosterState state, string scope, IRecordVerifier verifier)
    {
        SignedRecord record;
        try
        {
            record = SignedRecord.Parser.ParseFrom(reply);
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }

        var (lease, _) = LeaseRules.Verify(record, state, scope, verifier);
        if (lease is not null)
        {
            return lease.Role == HubLeaseLoop.Role ? new LeaseView(lease.HolderNode, lease.Epoch, lease.RenewedAtUnixMs) : null;
        }

        return Void(record, state, scope, verifier);
    }

    private static LeaseView? Void(SignedRecord record, RosterState state, string scope, IRecordVerifier verifier)
    {
        if (record.Type != RecordType.Lease)
        {
            return null;
        }

        LeaseRecord l;
        try
        {
            l = LeaseRecord.Parser.ParseFrom(record.Record);
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }

        var signedByStored = l.Scope == scope && l.Role == HubLeaseLoop.Role
            && state.AllNodeRecords.Any(n => n.Record.NodeId == l.HolderNode && verifier.SignedBy(record, n.Record.IdentityPublicKey.Span));
        return signedByStored ? new LeaseView(l.HolderNode, l.Epoch, l.RenewedAtUnixMs, HolderValid: false) : null;
    }
}
