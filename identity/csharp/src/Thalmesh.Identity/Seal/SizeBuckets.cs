using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>The size buckets and their exact plaintext lengths.</summary>
public static class SizeBuckets
{
    /// <summary>The buckets, smallest first, with their plaintext length.</summary>
    public static readonly IReadOnlyList<(SizeBucket Bucket, int Size)> All =
    [
        (SizeBucket._1K, 1024),
        (SizeBucket._4K, 4096),
        (SizeBucket._16K, 16384),
        (SizeBucket._64K, 65536),
    ];

    /// <summary>The exact plaintext length of <paramref name="bucket"/>, or 0 if unknown.</summary>
    public static int SizeOf(SizeBucket bucket)
    {
        foreach (var (b, size) in All)
        {
            if (b == bucket)
            {
                return size;
            }
        }

        return 0;
    }
}
