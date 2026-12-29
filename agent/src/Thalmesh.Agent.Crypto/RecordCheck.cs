using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The checks a roster record must pass to be stored, on the record and the stored naming records alone (contracts
/// 3.3): well formed (R1), no unknown fields in its envelope and at most 8 KiB (an epoch record or a claim at most 1 KiB), its scope, a signer whose kind fits the record type
/// (Scope and Admin records from the root only; Revocation records from the root or an admin key named by a stored
/// root-signed AdminRecord; NodeRecords and SchedulerClaims from such an admin key; EpochKeyRecords only from the identity key that a stored admin-signed
/// NodeRecord names for the record's own node, and not more than 2 minutes ahead of this clock), a signer without a
/// counting root revocation, and a signature that verifies. Other revocations and supersession are evaluation
/// questions (RosterLoader), never asked here; the per-signer cap is the copy's (<see cref="SignerCap"/>).
/// </summary>
internal static class RecordCheck
{
    /// <summary>The largest SignedRecord any store keeps.</summary>
    public const int MaxBytes = 8 * 1024;

    /// <summary>
    /// The largest EpochKeyRecord or SchedulerClaim (record bytes) a store keeps: 8 epoch records per node keep one
    /// admin's 1024 nodes within 8 MiB, and its 1024 claims stay within 1 MiB.
    /// </summary>
    public const int MaxSmallBytes = 1024;

    /// <summary>Whether record may be stored, given the keys the stored records name.</summary>
    public static bool Passes(SignedRecord record, RootKey root, NamedKeys named, long nowUnixMs)
    {
        if (record.Signature is null || record.CalculateSize() > MaxBytes || HasUnknownFields(record)
            || (record.Type is RecordType.EpochKey or RecordType.SchedulerClaim && record.Record.Length > MaxSmallBytes)
            || !RosterRecords.IsWellFormed(record) || RosterRecordKey.Of(record) is null || !KeyId.TryFromBytes(record.Signature.KeyId.Span, out var signer)
            || named.RootRevoked.Contains(signer))
        {
            return false;
        }

        try
        {
            var key = SignerFor(record, signer, root, named, nowUnixMs);
            return key is not null
                && ScopeOf(record) == root.Scope
                && key.Verify(RosterRecords.Context, RosterRecords.SignatureInput(record.Type, record.Record.Span), record.Signature.Value.Span);
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    // The key that may sign this type of record, if signer is one.
    private static IdentityPublicKey? SignerFor(SignedRecord record, KeyId signer, RootKey root, NamedKeys named, long now)
    {
        var isRoot = signer == root.PublicKey.KeyId;
        switch (record.Type)
        {
            case RecordType.Scope or RecordType.Admin:
                return isRoot ? root.PublicKey : null;
            case RecordType.Revocation:
                return isRoot ? root.PublicKey : named.Admins.GetValueOrDefault(signer);
            case RecordType.Node or RecordType.SchedulerClaim: // admins only
                return named.Admins.GetValueOrDefault(signer);
            case RecordType.EpochKey:
                var epoch = EpochKeyRecord.Parser.ParseFrom(record.Record);
                if (epoch.CreatedAtUnixMs > now + RosterLoader.SkewMs)
                {
                    return null;
                }

                return named.Nodes.TryGetValue(epoch.NodeId, out var keys) ? keys.GetValueOrDefault(signer) : null;
            default:
                return null;
        }
    }

    // The signature covers only type and record bytes; unknown envelope fields would make one record many.
    private static bool HasUnknownFields(SignedRecord record)
    {
        var canonical = new SignedRecord
        {
            Type = record.Type,
            Record = record.Record,
            Signature = new Signature { Algorithm = record.Signature.Algorithm, KeyId = record.Signature.KeyId, Value = record.Signature.Value },
        };
        return canonical.CalculateSize() != record.CalculateSize();
    }

    private static string ScopeOf(SignedRecord record) => record.Type switch
    {
        RecordType.Scope => ScopeRecord.Parser.ParseFrom(record.Record).Scope,
        RecordType.Admin => AdminRecord.Parser.ParseFrom(record.Record).Scope,
        RecordType.Node => NodeRecord.Parser.ParseFrom(record.Record).Scope,
        RecordType.EpochKey => EpochKeyRecord.Parser.ParseFrom(record.Record).Scope,
        RecordType.Revocation => RevocationRecord.Parser.ParseFrom(record.Record).Scope,
        RecordType.SchedulerClaim => SchedulerClaim.Parser.ParseFrom(record.Record).Scope,
        _ => string.Empty,
    };
}
