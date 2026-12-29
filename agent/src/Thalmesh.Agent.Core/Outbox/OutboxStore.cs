using System.Text.Json;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Outbox;

/// <summary>Reads and writes <see cref="OutboxEntry"/> values in the OUTBOX bucket, keyed by "<scope>.<hex envelope_id>".</summary>
public sealed class OutboxStore(IKvBucket bucket)
{
    /// <summary>Writes a new entry; false when its id is already in the outbox.</summary>
    public async Task<bool> AddAsync(OutboxEntry entry, CancellationToken ct = default) =>
        await bucket.CreateAsync(entry.Key, Encode(entry), ct) is not null;

    /// <summary>Overwrites an entry after a send.</summary>
    public Task SaveAsync(OutboxEntry entry, CancellationToken ct = default) => bucket.PutAsync(entry.Key, Encode(entry), ct);

    /// <summary>Removes an entry by its OUTBOX key (acked, expired or dropped); purged, so no delete markers pile up.</summary>
    public Task RemoveAsync(string key, CancellationToken ct = default) => bucket.PurgeAsync(key, ct);

    /// <summary>The entry of a scope and envelope id, or null.</summary>
    public async Task<OutboxEntry?> GetAsync(string scope, string id, CancellationToken ct = default)
    {
        var entry = await bucket.GetAsync(OutboxEntry.KeyOf(scope, id), ct);
        return entry is null ? null : Decode(entry.Value);
    }

    /// <summary>Every readable entry, plus the keys of values that do not parse (reported, never sent).</summary>
    public async Task<(List<OutboxEntry> Entries, List<string> Bad)> LoadAllAsync(CancellationToken ct = default)
    {
        var entries = new List<OutboxEntry>();
        var bad = new List<string>();
        await foreach (var kv in bucket.EntriesAsync(string.Empty, ct))
        {
            var entry = Decode(kv.Value);
            if (entry is null || entry.Key != kv.Key)
            {
                bad.Add(kv.Key);
                continue;
            }

            entries.Add(entry);
        }

        return (entries, bad);
    }

    private static byte[] Encode(OutboxEntry entry) =>
        JsonSerializer.SerializeToUtf8Bytes(entry, OutboxJsonContext.Default.OutboxEntry);

    private static OutboxEntry? Decode(byte[] value)
    {
        try
        {
            return JsonSerializer.Deserialize(value, OutboxJsonContext.Default.OutboxEntry);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
