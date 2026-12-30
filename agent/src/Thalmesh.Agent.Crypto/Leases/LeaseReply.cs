using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// What a hub answered to a lease.get: the lease that verified, or none. Epoch is the epoch the hub stores: that of the
/// lease, or that of a void one, which the next lease has to exceed (contracts 3.3); 0 when it stores none.
/// </summary>
public sealed record LeaseReply(SeenLease? Lease, ulong Epoch)
{
    /// <summary>The highest epoch a hub accepts; anything above it is not a lease.</summary>
    public const ulong MaxEpoch = 1_000_000_000;

    /// <summary>No lease.</summary>
    public static LeaseReply None { get; } = new(null, 0);

    /// <summary>
    /// Reads a reply. A record that does not verify is void when a NodeRecord among records names its holder with the
    /// key that signed it, as the hubs have it; anything else counts as no lease.
    /// </summary>
    public static LeaseReply Read(byte[] reply, string role, ScopeRoster roster, IReadOnlyList<SignedRecord> records)
    {
        SignedRecord signed;
        LeaseRecord lease;
        try
        {
            signed = SignedRecord.Parser.ParseFrom(reply);
            lease = LeaseRecord.Parser.ParseFrom(signed.Record);
        }
        catch (InvalidProtocolBufferException)
        {
            return None;
        }

        if (signed.Type != RecordType.Lease || lease.Scope != roster.Scope || lease.Role != role || lease.Epoch is 0 or > MaxEpoch)
        {
            return None;
        }

        if (roster.TryVerifyLease(signed, out var valid) && roster.TryGetNode(valid.HolderNode, out var holder))
        {
            return new LeaseReply(new SeenLease(role, valid.HolderNode, valid.Epoch, valid.RenewedAtUnixMs, holder.KeyId, signed), valid.Epoch);
        }

        return SignedByAStoredNode(signed, lease.HolderNode, records) ? new LeaseReply(null, lease.Epoch) : None;
    }

    private static bool SignedByAStoredNode(SignedRecord signed, string holder, IReadOnlyList<SignedRecord> records) => records
        .Where(r => r.Type == RecordType.Node)
        .Select(r => NodeRecord.Parser.ParseFrom(r.Record))
        .Any(n => n.NodeId == holder
            && IdentityPublicKey.TryParse(n.IdentityPublicKey.Span, out var key)
            && RosterRecords.VerifiedBy(signed, key));
}
