using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// An in-memory bucket whose next FailPuts puts and FailPurges purges throw, like a full bucket; CancelAtPut (counting
/// from 1) makes that put throw OperationCanceledException instead. Puts lists every key a put stored.
/// </summary>
internal sealed class FlakyBucket : IKvBucket
{
    private readonly MemoryKvBucket inner = new("ROSTER");

    public int FailPuts { get; set; }

    public int FailPurges { get; set; }

    public int CancelAtPut { get; set; }

    public List<string> Puts { get; } = [];

    public string Name => inner.Name;

    public Task<KvEntry?> GetAsync(string key, CancellationToken ct = default) => inner.GetAsync(key, ct);

    public Task<ulong> PutAsync(string key, byte[] value, CancellationToken ct = default)
    {
        if (CancelAtPut > 0 && --CancelAtPut == 0)
        {
            throw new OperationCanceledException("cancelled during a put");
        }

        if (FailPuts > 0)
        {
            FailPuts--;
            throw new IOException("bucket full");
        }

        Puts.Add(key);
        return inner.PutAsync(key, value, ct);
    }

    public Task<ulong?> CreateAsync(string key, byte[] value, CancellationToken ct = default) => inner.CreateAsync(key, value, ct);

    public Task<ulong?> UpdateAsync(string key, byte[] value, ulong revision, CancellationToken ct = default) => inner.UpdateAsync(key, value, revision, ct);

    public Task DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);

    public Task PurgeAsync(string key, CancellationToken ct = default)
    {
        if (FailPurges > 0)
        {
            FailPurges--;
            throw new IOException("purge failed");
        }

        return inner.PurgeAsync(key, ct);
    }

    public IAsyncEnumerable<KvEntry> EntriesAsync(string prefix, CancellationToken ct = default) => inner.EntriesAsync(prefix, ct);
}
