using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Thalmesh.Hub.Mail;

/// <summary>
/// Creates a scope's hub state idempotently at start: MAIL in the scope account, ROSTER and LEASE in the hub-only
/// account. ROSTER and LEASE are KV buckets created as plain streams, so that rollup headers and purges can be
/// refused (a KV client would create them with rollups allowed). Only the hub service ever writes them.
/// </summary>
public static class HubBuckets
{
    /// <summary>The roster bucket; readers verify every record, the bucket is only storage.</summary>
    public const string Roster = "ROSTER";

    /// <summary>The lease bucket: role.&lt;role&gt; keys holding signed lease records.</summary>
    public const string Lease = "LEASE";

    /// <summary>History kept per key in ROSTER and LEASE.</summary>
    public const int History = 8;

    /// <summary>The byte limit of a bucket, a last guard against flooding (ROSTER 256 MiB, contract 3.3).</summary>
    public static long MaxBytes(string bucket) => bucket == Roster ? 256L << 20 : 16L << 20;

    /// <summary>The stream config of a hardened KV bucket.</summary>
    public static StreamConfig BucketConfig(string bucket) => new($"KV_{bucket}", [$"$KV.{bucket}.>"])
    {
        MaxBytes = MaxBytes(bucket),
        Retention = StreamConfigRetention.Limits,
        Storage = StreamConfigStorage.File,
        NumReplicas = 1,
        MaxMsgsPerSubject = History,
        Discard = StreamConfigDiscard.New,
        AllowDirect = true,
        AllowRollupHdrs = false,
        DenyDelete = true,
        DenyPurge = true,
        DuplicateWindow = TimeSpan.FromMinutes(2),
    };

    /// <summary>Ensures MAIL through the scope account's context and ROSTER and LEASE through the hub-only one.</summary>
    public static async Task EnsureAsync(INatsJSContext scopeJs, INatsJSContext stateJs, string scope, CancellationToken ct = default)
    {
        await new MailStore(scopeJs, scope).EnsureStreamAsync(ct);
        await stateJs.CreateOrUpdateStreamAsync(BucketConfig(Roster), ct);
        await stateJs.CreateOrUpdateStreamAsync(BucketConfig(Lease), ct);
    }
}
