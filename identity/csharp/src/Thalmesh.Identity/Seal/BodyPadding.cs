using Google.Protobuf;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>Pads a SignedBody to exactly its size bucket (SPEC.md section 6, step 2).</summary>
public static class BodyPadding
{
    /// <summary>
    /// Serializes <paramref name="signed"/> with zero padding so the result is exactly the size of the
    /// smallest bucket that fits. Body (field 1) and signature (field 2) come in field order, then
    /// for a gap g > 0, padding (field 3) is appended: tag 0x1a, varint(n), n zero bytes with n &gt;= 1, costing
    /// 1 + len(varint(n)) + n. Gaps no n can hit (1, 2, 130, ...) take the next bucket (contracts 1.6).
    /// </summary>
    public static (byte[] Padded, SizeBucket Bucket) Pad(SignedBody signed)
    {
        var core = new SignedBody { Body = signed.Body, Signature = signed.Signature }.ToByteArray();
        foreach (var (bucket, size) in SizeBuckets.All)
        {
            var padded = PadTo(core, size);
            if (padded is not null)
            {
                return (padded, bucket);
            }
        }

        throw new SealRefusedException(SealRefusal.TooLarge, "body fits no size bucket exactly");
    }

    private static byte[]? PadTo(byte[] core, int size)
    {
        if (core.Length == size)
        {
            return core;
        }

        for (var varintLength = 1; varintLength <= 3; varintLength++)
        {
            var p = size - core.Length - 1 - varintLength;
            if (p < 1 || VarintSize(p) != varintLength)
            {
                continue;
            }

            var output = new byte[size];
            core.CopyTo(output, 0);
            var at = core.Length;
            output[at++] = 0x1a;
            for (var v = (uint)p; ; v >>= 7)
            {
                if (v < 0x80)
                {
                    output[at++] = (byte)v;
                    break;
                }

                output[at++] = (byte)(v | 0x80);
            }

            return output;
        }

        return null;
    }

    private static int VarintSize(int value)
    {
        var size = 1;
        for (var v = (uint)value; v >= 0x80; v >>= 7)
        {
            size++;
        }

        return size;
    }
}
