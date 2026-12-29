using System.Buffers.Binary;
using System.Text;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>The canonical byte strings derived from a routing header (SPEC.md section 6).</summary>
public static class EnvelopeHeader
{
    private const long Minute = 60_000;

    /// <summary>
    /// The additional data of a routing header: "thalmesh.v1.Header" || 0x00 || u32be(schema_major) ||
    /// u8(len(scope)) || scope || envelope_id(16) || u8(size_bucket) || u8(once) || i64be(expires_at_unix_ms).
    /// The bucket must be a known one, so its value fits the byte: an enum value of 257 would otherwise read as 1.
    /// </summary>
    public static byte[] Aad(RoutingHeader header)
    {
        if (!TokenRules.IsValidScope(header.Scope) || header.EnvelopeId.Length != 16 || SizeBuckets.SizeOf(header.SizeBucket) == 0)
        {
            throw new ArgumentException("header scope, envelope_id or size_bucket malformed", nameof(header));
        }

        var scope = Encoding.UTF8.GetBytes(header.Scope);

        var output = new List<byte>();
        output.AddRange("thalmesh.v1.Header"u8.ToArray());
        output.Add(0);
        output.AddRange(U32(header.SchemaMajor));
        output.Add((byte)scope.Length);
        output.AddRange(scope);
        output.AddRange(header.EnvelopeId.ToByteArray());
        output.Add((byte)header.SizeBucket);
        output.Add(header.Once ? (byte)1 : (byte)0);
        var expires = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(expires, header.ExpiresAtUnixMs);
        output.AddRange(expires);
        return [.. output];
    }

    /// <summary>The HPKE info of one wrap: "thalmesh.v1.wrap" || 0x00 || scope || 0x00 || epoch_key_id.</summary>
    public static byte[] WrapInfo(string scope, ReadOnlySpan<byte> epochKeyId)
    {
        var output = new List<byte>();
        output.AddRange("thalmesh.v1.wrap"u8.ToArray());
        output.Add(0);
        output.AddRange(Encoding.UTF8.GetBytes(scope));
        output.Add(0);
        output.AddRange(epochKeyId.ToArray());
        return [.. output];
    }

    /// <summary>
    /// Rounds a Body expiry up to a whole minute, as the header carries it; 0 stays 0. A negative expiry, or
    /// one above long.MaxValue - 59999 (where rounding up would overflow), has no header form: Ok is false,
    /// and a receiver treats it as a header mismatch (receiver rule 6).
    /// </summary>
    public static (long Value, bool Ok) HeaderExpiry(long bodyExpiresAtUnixMs)
    {
        if (bodyExpiresAtUnixMs == 0)
        {
            return (0, true);
        }

        if (bodyExpiresAtUnixMs < 0 || bodyExpiresAtUnixMs > long.MaxValue - (Minute - 1))
        {
            return (0, false);
        }

        return ((bodyExpiresAtUnixMs + Minute - 1) / Minute * Minute, true);
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}
