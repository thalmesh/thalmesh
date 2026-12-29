using Google.Protobuf;
using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// VerifyLease of the identity reference: a LEASE record of this scope whose holder is a valid node allowed the role,
/// signed by that node's identity key. The renewal and takeover rules come on top, in <see cref="LeaseStore"/>.
/// </summary>
public static class LeaseRules
{
    /// <summary>The decoded lease, or null with the reason it is refused.</summary>
    public static (LeaseRecord? Lease, string Reason) Verify(SignedRecord s, RosterState roster, string scope, IRecordVerifier v)
    {
        if (s.Type != RecordType.Lease)
        {
            return (null, "not a lease record");
        }

        LeaseRecord l;
        try
        {
            l = LeaseRecord.Parser.ParseFrom(s.Record);
        }
        catch (InvalidProtocolBufferException)
        {
            return (null, "record does not decode");
        }

        var holder = l.Scope == scope && Tokens.IsToken(l.Role) ? roster.ValidNode(l.HolderNode) : null;
        return holder is not null && holder.RolesAllowed.Contains(l.Role) && v.SignedBy(s, holder.IdentityPublicKey.Span)
            ? (l, "")
            : (null, "holder is not a valid node allowed the role, or did not sign");
    }
}
