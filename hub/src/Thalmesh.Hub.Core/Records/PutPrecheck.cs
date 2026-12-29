using Google.Protobuf;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The cheap checks on a put, run before the write lock: size, parse, a signature of the known algorithm with a
/// 16-byte key id, and a signer the roster knows. The verifier checks everything again under the lock.
/// </summary>
public static class PutPrecheck
{
    /// <summary>Largest SignedRecord the hub accepts.</summary>
    public const int MaxRecordBytes = 8 * 1024;

    /// <summary>Largest EpochKeyRecord or SchedulerClaim (as a SignedRecord) the hub accepts.</summary>
    public const int MaxSmallRecordBytes = 1024;

    /// <summary>Returns a refusal reason, or null with the parsed record.</summary>
    public static string? Check(byte[] data, IReadOnlySet<string> knownSigners, out SignedRecord? record)
    {
        record = null;
        if (data.Length == 0 || data.Length > MaxRecordBytes)
        {
            return $"a record must be 1 to {MaxRecordBytes} bytes";
        }

        try
        {
            record = SignedRecord.Parser.ParseFrom(data);
        }
        catch (InvalidProtocolBufferException)
        {
            return "not a SignedRecord";
        }

        if (IsSmall(record.Type) && data.Length > MaxSmallRecordBytes)
        {
            return $"an epoch key record or scheduler claim must be at most {MaxSmallRecordBytes} bytes";
        }

        if (SignedEnvelope.HasUnknownFields(record))
        {
            return "unknown fields in the SignedRecord envelope";
        }

        var sig = record.Signature;
        if (sig is null || sig.Algorithm != SignatureAlgorithm.EcdsaP256Sha256 || sig.KeyId.Length != 16 || sig.Value.Length != 64)
        {
            return "missing or unknown signature";
        }

        return knownSigners.Contains(RosterState.Hex(sig.KeyId)) ? null : Refusals.UnknownSigner;
    }

    /// <summary>The types that are replaced in place, so that their history counts too: a tighter limit.</summary>
    internal static bool IsSmall(RecordType type) => type is RecordType.EpochKey or RecordType.SchedulerClaim;
}
