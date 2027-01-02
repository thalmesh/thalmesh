using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Tests.Fakes;

/// <summary>A bucket that can lose the answer to a create: the value is stored, the caller gets an error.</summary>
internal sealed class LostReplyBucket(IKvBucket inner) : IKvBucket
{
    public bool LoseNextCreateReply { get; set; }

    public string Name => inner.Name;

    public async Task<ulong?> CreateAsync(string key, byte[] value, CancellationToken ct = default)
    {
        var revision = await inner.CreateAsync(key, value, ct);
        if (LoseNextCreateReply)
        {
            LoseNextCreateReply = false;
            throw new TimeoutException("no answer to the create");
        }

        return revision;
    }

    public Task<KvEntry?> GetAsync(string key, CancellationToken ct = default) => inner.GetAsync(key, ct);

    public Task<ulong> PutAsync(string key, byte[] value, CancellationToken ct = default) => inner.PutAsync(key, value, ct);

    public Task<ulong?> UpdateAsync(string key, byte[] value, ulong expected, CancellationToken ct = default) =>
        inner.UpdateAsync(key, value, expected, ct);

    public Task DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);

    public Task PurgeAsync(string key, CancellationToken ct = default) => inner.PurgeAsync(key, ct);

    public IAsyncEnumerable<KvEntry> EntriesAsync(string prefix, CancellationToken ct = default) => inner.EntriesAsync(prefix, ct);
}
