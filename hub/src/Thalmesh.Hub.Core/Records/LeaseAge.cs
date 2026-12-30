using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// How long a stored lease has gone without a renewal, by this hub's clock. For the hub role that is the time since it
/// was stored. For every other role it is also at least the time since renewed_at less 2 minutes: a lease copied from
/// another hub was stored here later than it was renewed, and the holder's clock may be 2 minutes behind while the
/// holder counts its 10 minutes by it. A lease stored more than 2 minutes in the future (this hub's clock was ahead
/// and was set back) counts from when this hub first looked at it, so it neither lives on until that time comes nor
/// ends at once. Not thread-safe; the hub API writes one record at a time.
/// </summary>
internal sealed class LeaseAge(TimeProvider clock)
{
    private readonly Dictionary<string, (string Record, long Since)> ahead = new(StringComparer.Ordinal);

    /// <summary>
    /// True when a lease ended by its renewal time alone, which every hub judges alike but for its clock: older than
    /// the takeover time plus the 2 minutes that a holder's clock may be behind.
    /// </summary>
    public static bool IsOver(LeaseRecord lease, DateTimeOffset now) => SinceRenewal(lease, now) >= LeaseStore.Takeover;

    /// <summary>The age of a stored lease.</summary>
    public TimeSpan Of(SignedRecord record, LeaseRecord lease, DateTimeOffset storedAt)
    {
        var age = SinceStored(record, lease, storedAt);
        var sinceRenewal = SinceRenewal(lease, clock.GetUtcNow());
        return lease.Role == HubLeaseLoop.Role || age > sinceRenewal ? age : sinceRenewal;
    }

    /// <summary>How long this hub has had a lease as it is, whatever its renewal time says.</summary>
    public TimeSpan SinceStored(SignedRecord record, LeaseRecord lease, DateTimeOffset storedAt)
    {
        var now = clock.GetUtcNow();
        return storedAt > now + RecordVerifier.Skew ? SinceFirstSeen(record, lease.Role) : now - storedAt;
    }

    // Only for a lease that was accepted once, so renewed_at is a real time.
    private static TimeSpan SinceRenewal(LeaseRecord lease, DateTimeOffset now) =>
        TimeSpan.FromMilliseconds(now.ToUnixTimeMilliseconds() - lease.RenewedAtUnixMs) - RecordVerifier.Skew;

    private TimeSpan SinceFirstSeen(SignedRecord record, string role)
    {
        var id = RecordOrder.Identity(record).Record;
        if (!ahead.TryGetValue(role, out var seen) || seen.Record != id)
        {
            ahead[role] = seen = (id, clock.GetTimestamp());
        }

        return clock.GetElapsedTime(seen.Since);
    }
}
