using Google.Protobuf;
using Thalmesh.Agent.Storage;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>The copy's start: reading each scope's bucket, and moving entries stored under an old key scheme.</summary>
public sealed partial class RosterCopy
{
    /// <summary>
    /// Reads every scope's copy from its bucket (agent start). An entry that does not parse is skipped and reported; a
    /// record under an old or wrong key is offered again (stored under its key if it still passes) and its old entry
    /// removed.
    /// </summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        foreach (var (scope, bucket) in buckets)
        {
            var copy = new Dictionary<string, SignedRecord>(StringComparer.Ordinal);
            var misplaced = new List<(string Key, SignedRecord Record)>();
            await foreach (var entry in bucket.EntriesAsync(string.Empty, ct))
            {
                if (Parse(scope, entry) is not { } record)
                {
                    continue;
                }

                if (RosterRecordKey.Of(record) == entry.Key)
                {
                    copy[entry.Key] = record;
                }
                else
                {
                    misplaced.Add((entry.Key, record));
                }
            }

            lock (gate)
            {
                copies[scope] = copy;
                states.Remove(scope);
            }

            await RekeyAsync(scope, bucket, misplaced, ct);
        }
    }

    private SignedRecord? Parse(string scope, KvEntry entry)
    {
        try
        {
            return SignedRecord.Parser.ParseFrom(entry.Value);
        }
        catch (InvalidProtocolBufferException)
        {
            warn?.Invoke("ROSTER_" + scope + " entry " + entry.Key + " does not parse; skipped");
            return null;
        }
    }

    // An old entry goes only once its record is held under its own key, or when the record no longer passes the
    // checks (it would never be stored again); one whose put failed stays for the next start. So does one refused by
    // signer_cap: it is offered again at every start, which costs one check and is harmless.
    private async Task RekeyAsync(string scope, IKvBucket bucket, List<(string Key, SignedRecord Record)> misplaced, CancellationToken ct)
    {
        if (misplaced.Count == 0 || !roots.TryGetValue(scope, out var root))
        {
            return;
        }

        warn?.Invoke("ROSTER_" + scope + ": " + misplaced.Count + " entries under an old or wrong key; offered again");
        if (!await TryAsync(scope, "re-offer of old entries", () => OfferAsync(scope, [.. misplaced.Select(m => m.Record)], ct)))
        {
            return;
        }

        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var named = StateOf(scope, root, now).Named;
        foreach (var (key, record) in misplaced)
        {
            if ((RosterRecordKey.Of(record) is not null && Settled(scope, record)) || !RecordCheck.Passes(record, root, named, now))
            {
                await TryAsync(scope, "purge of old entry " + key, () => bucket.PurgeAsync(key, ct));
            }
        }
    }
}
