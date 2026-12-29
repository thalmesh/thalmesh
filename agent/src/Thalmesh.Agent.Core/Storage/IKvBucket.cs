namespace Thalmesh.Agent.Storage;

/// <summary>
/// The small part of a JetStream key-value bucket the agent uses. The production implementation sits on the node's
/// own nats-server; tests use <see cref="MemoryKvBucket"/>. Keys follow the NATS KV key rules ([-/_=.a-zA-Z0-9]).
/// </summary>
public interface IKvBucket
{
    /// <summary>The bucket's name, e.g. OUTBOX.</summary>
    string Name { get; }

    /// <summary>The current entry of a key, or null when the key is absent or deleted.</summary>
    Task<KvEntry?> GetAsync(string key, CancellationToken ct = default);

    /// <summary>Writes a value whatever was there and returns the new revision.</summary>
    Task<ulong> PutAsync(string key, byte[] value, CancellationToken ct = default);

    /// <summary>Writes a value only when the key is absent; returns null when it already exists.</summary>
    Task<ulong?> CreateAsync(string key, byte[] value, CancellationToken ct = default);

    /// <summary>Writes a value only when the key is still at revision; returns null when it moved on.</summary>
    Task<ulong?> UpdateAsync(string key, byte[] value, ulong revision, CancellationToken ct = default);

    /// <summary>Deletes a key; deleting an absent key is not an error.</summary>
    Task DeleteAsync(string key, CancellationToken ct = default);

    /// <summary>Removes a key and its history, leaving no delete marker behind.</summary>
    Task PurgeAsync(string key, CancellationToken ct = default);

    /// <summary>Every live entry whose key starts with prefix ("" for all).</summary>
    IAsyncEnumerable<KvEntry> EntriesAsync(string prefix, CancellationToken ct = default);
}
