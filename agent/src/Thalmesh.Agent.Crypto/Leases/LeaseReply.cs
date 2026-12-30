using Google.Protobuf;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// What a hub answered to a lease.get: the lease that verified, or none. Epoch is the epoch the hub stores, also that
/// of a record that does not verify (0: it stores none).
/// </summary>
public sealed record LeaseReply(SeenLease? Lease, ulong Epoch)
{
    /// <summary>The highest epoch a hub accepts; anything above it is not a lease.</summary>
    public const ulong MaxEpoch = 1_000_000_000_000;

    /// <summary>The largest record a store takes (contracts 3.3).</summary>
    public const int MaxBytes = 8 * 1024;

    /// <summary>No lease.</summary>
    public static LeaseReply None { get; } = new(null, 0);

    /// <summary>
    /// Reads a reply. A record that does not verify names no holder, but its epoch counts: the hub compares the next
    /// lease with it. It may be the void lease of a node this agent has no record of any more, because the root
    /// revoked the admin that enrolled it.
    /// </summary>
    public static LeaseReply Read(byte[] reply, string role, ScopeRoster roster)
    {
        if (reply.Length > MaxBytes)
        {
            return None;
        }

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

        return roster.TryVerifyLease(signed, out var valid) && roster.TryGetNode(valid.HolderNode, out var holder)
            ? new LeaseReply(new SeenLease(role, valid.HolderNode, valid.Epoch, valid.RenewedAtUnixMs, holder.KeyId, signed), valid.Epoch)
            : new LeaseReply(null, lease.Epoch);
    }
}
