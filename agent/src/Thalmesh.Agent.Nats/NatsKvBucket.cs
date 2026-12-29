using System.Runtime.CompilerServices;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using NATS.Client.KeyValueStore;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Nats;

/// <summary>An <see cref="IKvBucket"/> on a JetStream KV bucket of the node's own server (file storage, history 1).</summary>
public sealed class NatsKvBucket : IKvBucket
{
    private static readonly NatsRawSerializer<byte[]> Raw = NatsRawSerializer<byte[]>.Default;
    private readonly INatsKVStore store;
    private readonly INatsJSContext js;

    private NatsKvBucket(INatsKVStore store, INatsJSContext js)
    {
        this.store = store;
        this.js = js;
    }

    /// <inheritdoc/>
    public string Name => store.Bucket;

    /// <summary>
    /// Creates or opens a bucket; maxAge null keeps keys until deleted. Rollup headers are switched off on its
    /// stream (contracts 3.4), so nothing published into the bucket can wipe it.
    /// </summary>
    public static Task<NatsKvBucket> OpenAsync(INatsJSContext js, string name, TimeSpan? maxAge, CancellationToken ct = default) =>
        OpenAsync(js, name, maxAge, null, ct);

    /// <summary>Creates or opens a bucket, as above, with a byte limit (puts past it are refused).</summary>
    public static async Task<NatsKvBucket> OpenAsync(INatsJSContext js, string name, TimeSpan? maxAge, long? maxBytes, CancellationToken ct = default)
    {
        var config = new NatsKVConfig(name) { History = 1, Storage = NatsKVStorageType.File };
        if (maxAge is { } age)
        {
            config = config with { MaxAge = age };
        }

        if (maxBytes is { } bytes)
        {
            config = config with { MaxBytes = bytes };
        }

        var store = await new NatsKVContext(js).CreateOrUpdateStoreAsync(config, ct);
        var stream = await js.GetStreamAsync("KV_" + name, cancellationToken: ct);
        if (stream.Info.Config.AllowRollupHdrs)
        {
            await js.UpdateStreamAsync(stream.Info.Config with { AllowRollupHdrs = false }, ct);
        }

        return new NatsKvBucket(store, js);
    }

    /// <inheritdoc/>
    public async Task<KvEntry?> GetAsync(string key, CancellationToken ct = default)
    {
        var result = await store.TryGetEntryAsync(key, 0, Raw, ct);
        if (!result.Success)
        {
            return result.Error is NatsKVKeyNotFoundException or NatsKVKeyDeletedException ? null : throw result.Error;
        }

        return new KvEntry(key, result.Value.Value ?? [], result.Value.Revision);
    }

    /// <inheritdoc/>
    public async Task<ulong> PutAsync(string key, byte[] value, CancellationToken ct = default) =>
        await store.PutAsync(key, value, Raw, ct);

    /// <inheritdoc/>
    public async Task<ulong?> CreateAsync(string key, byte[] value, CancellationToken ct = default)
    {
        var result = await store.TryCreateAsync(key, value, Raw, ct);
        if (result.Success)
        {
            return result.Value;
        }

        return result.Error is NatsKVCreateException ? null : throw result.Error;
    }

    /// <inheritdoc/>
    public async Task<ulong?> UpdateAsync(string key, byte[] value, ulong revision, CancellationToken ct = default)
    {
        var result = await store.TryUpdateAsync(key, value, revision, Raw, ct);
        if (result.Success)
        {
            return result.Value;
        }

        return result.Error is NatsKVWrongLastRevisionException ? null : throw result.Error;
    }

    /// <inheritdoc/>
    public Task DeleteAsync(string key, CancellationToken ct = default) => store.DeleteAsync(key, cancellationToken: ct).AsTask();

    /// <inheritdoc/>
    /// <remarks>A purge of the key's subject through the stream API: the KV purge would need rollup headers.</remarks>
    public async Task PurgeAsync(string key, CancellationToken ct = default) =>
        await js.PurgeStreamAsync("KV_" + store.Bucket, new StreamPurgeRequest { Filter = "$KV." + store.Bucket + "." + key }, ct);

    /// <inheritdoc/>
    public async IAsyncEnumerable<KvEntry> EntriesAsync(string prefix, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var keys = new List<string>();
        await foreach (var key in store.GetKeysAsync(cancellationToken: ct))
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                keys.Add(key);
            }
        }

        foreach (var key in keys)
        {
            if (await GetAsync(key, ct) is { } entry)
            {
                yield return entry;
            }
        }
    }
}
