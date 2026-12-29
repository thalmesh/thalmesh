using System.Runtime.CompilerServices;

namespace Thalmesh.Agent.Storage;

/// <summary>An in-memory bucket with the same create and compare-and-set rules as JetStream KV.</summary>
public sealed class MemoryKvBucket(string name) : IKvBucket
{
    private readonly Dictionary<string, KvEntry> entries = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private ulong revision;

    /// <inheritdoc/>
    public string Name => name;

    /// <summary>Number of live keys.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    /// <summary>When set, every write throws this; lets tests fail the store.</summary>
    public Exception? FailWrites { get; set; }

    /// <summary>When set, every read of one key throws this.</summary>
    public Exception? FailReads { get; set; }

    /// <inheritdoc/>
    public Task<KvEntry?> GetAsync(string key, CancellationToken ct = default)
    {
        lock (gate)
        {
            if (FailReads is not null)
            {
                throw FailReads;
            }

            return Task.FromResult(entries.GetValueOrDefault(key));
        }
    }

    /// <inheritdoc/>
    public Task<ulong> PutAsync(string key, byte[] value, CancellationToken ct = default)
    {
        lock (gate)
        {
            return Task.FromResult(Write(key, value));
        }
    }

    /// <inheritdoc/>
    public Task<ulong?> CreateAsync(string key, byte[] value, CancellationToken ct = default)
    {
        lock (gate)
        {
            if (entries.ContainsKey(key))
            {
                return Task.FromResult<ulong?>(null);
            }

            return Task.FromResult<ulong?>(Write(key, value));
        }
    }

    /// <inheritdoc/>
    public Task<ulong?> UpdateAsync(string key, byte[] value, ulong expected, CancellationToken ct = default)
    {
        lock (gate)
        {
            var current = entries.GetValueOrDefault(key)?.Revision ?? 0;
            if (current != expected)
            {
                return Task.FromResult<ulong?>(null);
            }

            return Task.FromResult<ulong?>(Write(key, value));
        }
    }

    /// <inheritdoc/>
    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        lock (gate)
        {
            ThrowIfFailing();
            entries.Remove(key);
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc/>
    public Task PurgeAsync(string key, CancellationToken ct = default) => DeleteAsync(key, ct);

    /// <inheritdoc/>
    public async IAsyncEnumerable<KvEntry> EntriesAsync(string prefix, [EnumeratorCancellation] CancellationToken ct = default)
    {
        KvEntry[] snapshot;
        lock (gate)
        {
            snapshot = entries.Values.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        }

        foreach (var entry in snapshot)
        {
            ct.ThrowIfCancellationRequested();
            yield return entry;
        }

        await Task.CompletedTask;
    }

    private ulong Write(string key, byte[] value)
    {
        ThrowIfFailing();
        revision++;
        entries[key] = new KvEntry(key, value, revision);
        return revision;
    }

    private void ThrowIfFailing()
    {
        if (FailWrites is not null)
        {
            throw FailWrites;
        }
    }
}
