using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The storage key of a roster record in ROSTER_&lt;scope&gt;. Storage is monotone (contracts 3.3): every record
/// that passes the checks on the record alone is kept under a key of its own, so arrival order never changes the end
/// state, and validity is decided only when the roster is evaluated. Revocations are keyed per revoked key, signer and
/// record (revoked.&lt;key&gt;.&lt;signer&gt;.&lt;sha256(record)[0:16]&gt;). What is superseded: a node's own older
/// epoch keys, and a signer's lower claim for the same host and role (claim.&lt;host&gt;.&lt;signer&gt;.&lt;role&gt;, "-" for no role).
/// </summary>
public static class RosterRecordKey
{
    /// <summary>Epoch records kept per node: the newest by created_at (capped at now + skew).</summary>
    public const int EpochsKept = 8;

    /// <summary>The key of a record, or null for one that is not kept (lease, unknown, unparsable).</summary>
    public static string? Of(SignedRecord record)
    {
        try
        {
            var hash = Hash(record);
            return record.Type switch
            {
                RecordType.Scope => "scope." + hash,
                RecordType.Admin => "admin." + Hex(AdminRecord.Parser.ParseFrom(record.Record).KeyId) + "." + hash,
                RecordType.Node => NodeId(NodeRecord.Parser.ParseFrom(record.Record).NodeId, "node.", hash),
                RecordType.EpochKey => NodeId(EpochKeyRecord.Parser.ParseFrom(record.Record).NodeId, "epoch.", hash),
                RecordType.Revocation => "revoked." + Hex(RevocationRecord.Parser.ParseFrom(record.Record).KeyId) + "." + Hex(record.Signature?.KeyId ?? ByteString.Empty) + "." + RecordHash(record),
                RecordType.SchedulerClaim => ClaimKey(SchedulerClaim.Parser.ParseFrom(record.Record), record),
                _ => null,
            };
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether record replaces the stored one under the same key: only a claim with a higher epoch does. A lower claim
    /// of the same signer never counts beside it, and conflicting claims name different roles, so both stay.
    /// </summary>
    public static bool Replaces(SignedRecord record, SignedRecord stored) =>
        record.Type == RecordType.SchedulerClaim && stored.Type == RecordType.SchedulerClaim
        && SchedulerClaim.Parser.ParseFrom(record.Record).Epoch > SchedulerClaim.Parser.ParseFrom(stored.Record).Epoch;

    /// <summary>The key prefix of a node's epoch records ("epoch.&lt;node&gt;."), for pruning.</summary>
    public static string EpochPrefix(string node) => "epoch." + node + ".";

    private static string? NodeId(string id, string prefix, string hash) => Tokens.IsValidName(id) ? prefix + id + "." + hash : null;

    // Null for a claim that breaks C2: it can never count, and must not replace one that does.
    private static string? ClaimKey(SchedulerClaim claim, SignedRecord record) =>
        TokenRules.IsValidNodeId(claim.HostNodeId) && claim.Epoch > 0
        && (claim.SchedulerRole.Length == 0 || TokenRules.IsValidRole(claim.SchedulerRole))
            ? "claim." + claim.HostNodeId + "." + Hex(record.Signature?.KeyId ?? ByteString.Empty) + "." + (claim.SchedulerRole.Length > 0 ? claim.SchedulerRole : "-")
            : null;

    private static string Hex(ByteString bytes) => bytes.Length is > 0 and <= 32 ? Convert.ToHexStringLower(bytes.Span) : "none";

    // A revocation's own part of its key: 16 bytes of SHA-256 over the record bytes, so every distinct revocation of a
    // key by a signer stays (a corrected re-issue is never blocked by a first one that evaluation does not count).
    private static string RecordHash(SignedRecord record) => Convert.ToHexStringLower(SHA256.HashData(record.Record.Span).AsSpan(0, 16));

    // 16 bytes of SHA-256 over u8(type) || record bytes || signer key_id, as received (contracts 3.3). Never the
    // signature value: ECDSA signatures are malleable, so a high-S twin of a stored record must land on the same key
    // (and, storage being monotone, be ignored) rather than become a second entry.
    private static string Hash(SignedRecord record)
    {
        var keyId = record.Signature is null ? ReadOnlySpan<byte>.Empty : record.Signature.KeyId.Span;
        var input = new byte[1 + record.Record.Length + keyId.Length];
        input[0] = (byte)record.Type;
        record.Record.Span.CopyTo(input.AsSpan(1));
        keyId.CopyTo(input.AsSpan(1 + record.Record.Length));
        return Convert.ToHexStringLower(SHA256.HashData(input).AsSpan(0, 16));
    }
}
