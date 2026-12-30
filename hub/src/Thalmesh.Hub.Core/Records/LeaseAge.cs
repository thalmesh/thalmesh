using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// How long a stored lease has gone without a renewal, by this hub's clock. For the hub role that is the time since it
/// was stored. For every other role it is the longer of that and the time since renewed_at: a lease copied from another
/// hub was stored here later than it was renewed. A lease stored more than 2 minutes in the future (this hub's clock
/// was ahead and was set back) counts from when this hub first looked at it, so it neither lives on until that time
/// comes nor ends at once. Not thread-safe; the hub API writes one record at a time.
/// </summary>
internal sealed class LeaseAge(TimeProvider clock)
{
    private readonly Dictionary<string, (string Record, long Since)> ahead = new(StringComparer.Ordinal);

    /// <summary>The age of a stored lease.</summary>
    public TimeSpan Of(SignedRecord record, LeaseRecord lease, DateTimeOffset storedAt)
    {
        var now = clock.GetUtcNow();
        var age = storedAt > now + RecordVerifier.Skew ? SinceFirstSeen(record, lease.Role) : now - storedAt;
        if (lease.Role == HubLeaseLoop.Role)
        {
            return age;
        }

        var sinceRenewal = now - DateTimeOffset.FromUnixTimeMilliseconds(lease.RenewedAtUnixMs);
        return sinceRenewal > age ? sinceRenewal : age;
    }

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
