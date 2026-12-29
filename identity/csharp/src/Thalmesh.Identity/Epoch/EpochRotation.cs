using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Epoch;

/// <summary>The rotation rules of contracts 1.3 (SPEC.md section 3).</summary>
public static partial class EpochRotation
{
    /// <summary>How long a key is kept after its successor was published: 7 days of mail plus a day.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(8);

    /// <summary>Rotation interval of nodes.</summary>
    public static readonly TimeSpan NodeInterval = TimeSpan.FromHours(24);

    /// <summary>Rotation interval of the app.</summary>
    public static readonly TimeSpan AppInterval = TimeSpan.FromHours(6);

    /// <summary>
    /// The ids of keys that must be deleted at <paramref name="nowUnixMs"/>: a key goes
    /// <see cref="Retention"/> after its successor was published (superseded_at, contracts 1.3). A key whose
    /// successor was never published is never deletable, nor is the newest key, so a device that was off for
    /// days still opens what was sealed to its last key. Sorted by id.
    /// </summary>
    public static IReadOnlyList<KeyId> Deletable(IReadOnlyList<EpochKeyPair> keys, long nowUnixMs)
    {
        if (keys.Count == 0)
        {
            return [];
        }

        var current = Newest(keys);
        return keys
            .Where(k => k.Id != current.Id && k.SupersededAtUnixMs != 0 && DeletableAt(k.SupersededAtUnixMs, nowUnixMs))
            .Select(k => k.Id)
            .Order()
            .ToList();
    }

    /// <summary>now >= superseded + Retention, saturating: a superseded_at so large that the sum would overflow is never due.</summary>
    internal static bool DeletableAt(long supersededAtUnixMs, long nowUnixMs)
    {
        var retention = (long)Retention.TotalMilliseconds;
        return supersededAtUnixMs <= long.MaxValue - retention && nowUnixMs >= supersededAtUnixMs + retention;
    }

    /// <summary>The key with the latest created_at; on a tie the greater id, so every call picks the same one.</summary>
    internal static EpochKeyPair Newest(IReadOnlyList<EpochKeyPair> keys)
    {
        var best = keys[0];
        foreach (var key in keys.Skip(1))
        {
            if (key.CreatedAtUnixMs > best.CreatedAtUnixMs
                || (key.CreatedAtUnixMs == best.CreatedAtUnixMs && key.Id.CompareTo(best.Id) > 0))
            {
                best = key;
            }
        }

        return best;
    }

    /// <summary>True when a rotation is due: no key yet, or the newest is at least <paramref name="interval"/> old.</summary>
    public static bool Due(IReadOnlyList<EpochKeyPair> keys, long nowUnixMs, TimeSpan interval)
    {
        return keys.Count == 0 || nowUnixMs - keys.Max(k => k.CreatedAtUnixMs) >= (long)interval.TotalMilliseconds;
    }

    /// <summary>Builds the signed EpochKeyRecord that publishes <paramref name="key"/>.</summary>
    public static SignedRecord Record(IIdentitySigner signer, string scope, string nodeId, EpochKeyPair key)
    {
        return RosterRecords.Sign(signer, RecordType.EpochKey, new EpochKeyRecord
        {
            Scope = scope,
            NodeId = nodeId,
            EpochKeyId = ByteString.CopyFrom(key.Id.Span),
            PublicKey = ByteString.CopyFrom(key.PublicKey()),
            CreatedAtUnixMs = key.CreatedAtUnixMs,
        });
    }

    /// <summary>
    /// How old a destination's epoch key is at <paramref name="nowUnixMs"/>. Senders log a warning above 7
    /// days and still send; the app warns about its own key above 3 days (contracts 1.3).
    /// </summary>
    public static TimeSpan Age(RosterEpochKey key, long nowUnixMs)
    {
        // Saturates instead of throwing on a created_at far in the past (or an odd one).
        var ms = (Int128)nowUnixMs - key.CreatedAtUnixMs;
        var limit = (Int128)(TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond);
        return new TimeSpan((long)Int128.Clamp(ms, -limit, limit) * TimeSpan.TicksPerMillisecond);
    }
}
