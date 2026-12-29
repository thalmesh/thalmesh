using System.Text.Json;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Receive;

/// <summary>The INBOX bucket, keyed "&lt;scope&gt;.&lt;sender node&gt;.&lt;hex envelope_id&gt;" (contracts 3.4, C4).</summary>
public sealed class InboxStore(IKvBucket bucket)
{
    /// <summary>The key of an envelope.</summary>
    public static string Key(string scope, string node, string idHex) => scope + "." + node + "." + idHex;

    /// <summary>True when the envelope was filed before (inside the bucket's 9-day max age).</summary>
    public async Task<bool> SeenAsync(string key, CancellationToken ct = default) => await bucket.GetAsync(key, ct) is not null;

    /// <summary>Files an envelope; false when it was filed before (the dedup).</summary>
    public async Task<bool> FileAsync(string key, InboxRecord record, CancellationToken ct = default) =>
        await bucket.CreateAsync(key, Encode(record), ct) is not null;

    /// <summary>The record of a key, or null.</summary>
    public async Task<InboxRecord?> GetAsync(string key, CancellationToken ct = default)
    {
        var entry = await bucket.GetAsync(key, ct);
        return entry is null ? null : Decode(entry.Value);
    }

    /// <summary>Marks a record delivered and drops its Body bytes.</summary>
    public Task MarkDeliveredAsync(string key, InboxRecord record, CancellationToken ct = default) =>
        bucket.PutAsync(key, Encode(record with { Delivered = true, Body = [] }), ct);

    /// <summary>Every filed record not yet delivered, with its key.</summary>
    public async Task<List<(string Key, InboxRecord Record)>> UndeliveredAsync(CancellationToken ct = default)
    {
        var list = new List<(string, InboxRecord)>();
        await foreach (var entry in bucket.EntriesAsync(string.Empty, ct))
        {
            if (Decode(entry.Value) is { Delivered: false } record)
            {
                list.Add((entry.Key, record));
            }
        }

        return list;
    }

    private static byte[] Encode(InboxRecord record) => JsonSerializer.SerializeToUtf8Bytes(record, ReceiveJsonContext.Default.InboxRecord);

    private static InboxRecord? Decode(byte[] value)
    {
        try
        {
            return JsonSerializer.Deserialize(value, ReceiveJsonContext.Default.InboxRecord);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
