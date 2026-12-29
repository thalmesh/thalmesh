using System.Security.Cryptography;
using System.Text;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The contract's key ids and record signatures on P-256, through the identity library; only the epoch key id, which
/// the library keeps internal, is derived here.
/// </summary>
public static class P256
{
    private static readonly byte[] EpochKeyIdContext = Encoding.ASCII.GetBytes("thalmesh.v1.epoch-key-id");

    /// <summary>The key id of a P-256 point (identity library), or an empty array when it is not one.</summary>
    public static byte[] KeyId(ReadOnlySpan<byte> point) => IdentityPublicKey.TryParse(point, out var k) ? k.KeyId.ToBytes() : [];

    /// <summary>epoch_key_id = SHA-256("thalmesh.v1.epoch-key-id" || 0x00 || SEC1 point)[0:16].</summary>
    public static byte[] EpochKeyId(ReadOnlySpan<byte> point)
    {
        var input = new byte[EpochKeyIdContext.Length + 1 + point.Length];
        EpochKeyIdContext.CopyTo(input, 0);
        point.CopyTo(input.AsSpan(EpochKeyIdContext.Length + 1));
        return SHA256.HashData(input)[..16];
    }

    /// <summary>True when point is a 65-byte SEC1 uncompressed point on P-256 (identity library).</summary>
    public static bool IsPoint(ReadOnlySpan<byte> point) => IdentityPublicKey.TryParse(point, out _);

    /// <summary>The signed bytes of a record: "thalmesh.v1.RosterRecord" || 0x00 || u8(type) || record (identity library).</summary>
    public static byte[] RecordSignatureInput(int type, ReadOnlySpan<byte> record) =>
        IdentityPublicKey.SignatureInput(RosterRecords.Context, RosterRecords.SignatureInput((Messaging.V1.RecordType)type, record));
}
