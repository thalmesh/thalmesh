using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Serves the hub API of one scope in queue group "hub": roster.put/get and lease.put/get, and publishes each newly
/// stored roster record on roster.watch. It answers only to reply subjects that start with "_INBOX_"; any other reply
/// subject is dropped and counted, so an answer can never land in a stream. Writes are serialized. Answers are
/// advisory: a reader verifies every record from a reply or the watch itself, and an admin storing a revocation
/// reads it back from every reachable hub.
/// </summary>
public sealed class HubApiServer
{
    /// <summary>Most records in one roster.get chunk.</summary>
    public const int ChunkSize = 256;

    /// <summary>Most record bytes in one roster.get chunk.</summary>
    public const int ChunkBytes = 256 * 1024;

    private readonly INatsConnection conn;
    private readonly string scope;
    private readonly RosterStore roster;
    private readonly LeaseStore lease;
    private readonly IRecordVerifier verifier;
    private readonly Action<string> log;
    private readonly SemaphoreSlim writes = new(1, 1);
    private long dropped;
    private long capped;

    /// <summary>Creates the server on the hub service's scope-account connection.</summary>
    public HubApiServer(INatsConnection conn, string scope, RosterStore roster, LeaseStore lease, IRecordVerifier verifier, Action<string> log)
    {
        this.conn = conn;
        this.scope = scope;
        this.roster = roster;
        this.lease = lease;
        this.verifier = verifier;
        this.log = log;
    }

    /// <summary>
    /// The other hubs' part in the leases of every role but the hubs' own; null when this hub knows no other hub and
    /// decides alone. Set before the server runs.
    /// </summary>
    public RoleLeaseShare? Share { get; set; }

    /// <summary>Requests whose reply subject was not an _INBOX_ subject, dropped unanswered.</summary>
    public long Dropped => Interlocked.Read(ref dropped);

    /// <summary>Roster puts refused because their signer reached its per-signer cap.</summary>
    public long Capped => Interlocked.Read(ref capped);

    /// <summary>Serves until ct is cancelled. Returns once all subscriptions are up via <paramref name="ready"/>.</summary>
    public async Task RunAsync(TaskCompletionSource? ready, CancellationToken ct)
    {
        var subs = new List<INatsSub<byte[]>>
        {
            await conn.SubscribeCoreAsync<byte[]>(HubApi.RosterPut(scope), HubApi.QueueGroup, cancellationToken: ct),
            await conn.SubscribeCoreAsync<byte[]>(HubApi.RosterGet(scope), HubApi.QueueGroup, cancellationToken: ct),
            await conn.SubscribeCoreAsync<byte[]>(HubApi.LeasePut(scope), HubApi.QueueGroup, cancellationToken: ct),
            await conn.SubscribeCoreAsync<byte[]>(HubApi.LeaseGet(scope), HubApi.QueueGroup, cancellationToken: ct),
        };
        await conn.PingAsync(ct);
        ready?.TrySetResult();
        try
        {
            // A serve loop ends only when its subscription ends; then the server stops, so the service restarts.
            var loops = subs.Select(s => ServeAsync(s, ct)).ToList();
            await Task.WhenAny(loops);
            if (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException("a hub API subscription ended");
            }

            await Task.WhenAll(loops);
        }
        finally
        {
            foreach (var s in subs)
            {
                await s.DisposeAsync();
            }
        }
    }

    private async Task ServeAsync(INatsSub<byte[]> sub, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var msg in sub.Msgs.ReadAllAsync(ct))
                {
                    await AnswerAsync(msg, ct);
                }

                return; // the subscription ended
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log($"hub API loop on {sub.Subject} recovered from: {e.Message}");
            }
        }
    }

    private async Task AnswerAsync(NatsMsg<byte[]> msg, CancellationToken ct)
    {
        if (msg.ReplyTo is not { } reply || !reply.StartsWith("_INBOX_", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref dropped);
            return;
        }

        byte[] answer;
        try
        {
            answer = await HandleAsync(msg.Subject, msg.Data ?? [], msg.Headers?.ContainsKey(RoleLeaseShare.ForwardedHeader) == true, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log($"hub API {msg.Subject} failed: {e.Message}");
            if (!IsPut(msg.Subject))
            {
                // No answer: a reader must not take an empty reply for an empty roster or lease. The requester waits for its
                // timeout and counts this hub as unreachable this time, which is the safe reading.
                return;
            }

            answer = Refuse("internal error");
        }

        await conn.PublishAsync(reply, answer, cancellationToken: ct);
    }

    private bool IsPut(string subject) => subject == HubApi.RosterPut(scope) || subject == HubApi.LeasePut(scope);

    private static byte[] Refuse(string reason) => new PutResult { Ok = false, Reason = reason }.ToByteArray();

    internal async Task<byte[]> HandleAsync(string subject, byte[] data, bool forwarded, CancellationToken ct)
    {
        if (subject == HubApi.LeaseGet(scope))
        {
            var l = await lease.GetAsync(LeaseGet.Parser.ParseFrom(data).Role, ct);
            return l is null ? [] : l.Value.Record.ToByteArray();
        }

        if (subject == HubApi.RosterGet(scope))
        {
            // Reads the snapshot published after the last change: never waits on a put.
            return (await GetChunkAsync(RosterGet.Parser.ParseFrom(data).AfterRevision, ct)).ToByteArray();
        }

        // The cheap checks run before the write lock, so junk cannot hold up a real put.
        var refusal = PutPrecheck.Check(data, roster.KnownSigners, out var record);
        if (refusal is not null)
        {
            return Refuse(refusal);
        }

        // Outside the write lock: this waits for another hub.
        if (subject == HubApi.LeasePut(scope) && Share is { } share && SharedRole(record!) is { } role
            && await share.DecideElsewhereAsync(record!, role, forwarded, ct) is { } decided)
        {
            return decided.ToByteArray();
        }

        await writes.WaitAsync(ct);
        try
        {
            var reason = subject == HubApi.RosterPut(scope) ? await PutRosterAsync(record!, ct) : await PutLeaseAsync(record!, ct);
            return new PutResult { Ok = reason is null, Reason = reason ?? "" }.ToByteArray();
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>Keeps a lease read from another hub if it is to replace the stored one; see <see cref="LeaseStore.MergeAsync"/>.</summary>
    public async Task<bool> MergeLeaseAsync(SignedRecord record, CancellationToken ct)
    {
        await writes.WaitAsync(ct);
        try
        {
            return await lease.MergeAsync(scope, record, await roster.StateAsync(ct), verifier, ct);
        }
        finally
        {
            writes.Release();
        }
    }

    // The role of a lease that the hubs share, or null: the hubs' own role, or a record the store will refuse anyway.
    private static string? SharedRole(SignedRecord record)
    {
        try
        {
            return record.Type == RecordType.Lease && LeaseRecord.Parser.ParseFrom(record.Record).Role is var role && role != HubLeaseLoop.Role ? role : null;
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }

    private async Task<string?> PutRosterAsync(SignedRecord record, CancellationToken ct)
    {
        var (verdict, outcome) = await roster.PutAsync(record, ct);
        if (verdict.Reason == SignerBounds.CapReason)
        {
            var n = Interlocked.Increment(ref capped);
            log($"roster put refused: signer {RosterState.Hex(record.Signature.KeyId)} is at its cap of {SignerBounds.Cap} records of type {record.Type} ({n} such refusals)");
        }

        if (!verdict.Ok)
        {
            return verdict.Reason;
        }

        switch (outcome)
        {
            case PutOutcome.Stored:
                await conn.PublishAsync(HubApi.RosterWatch(scope), record.ToByteArray(), cancellationToken: ct);
                return null;
            default:
                return "superseded"; // already stored, or older than what is: nothing changed (3.3)
        }
    }

    private async Task<string?> PutLeaseAsync(SignedRecord record, CancellationToken ct) =>
        await lease.PutAsync(scope, record, await roster.StateAsync(ct), verifier, ct);

    private async Task<RosterChunk> GetChunkAsync(ulong after, CancellationToken ct) =>
        Chunk(await roster.EntriesAsync(ct), after);

    /// <summary>
    /// The page of records after a revision. A chunk ends at 256 records or 256 KiB, whichever comes first, so it
    /// always fits the server's max_payload (records are at most 8 KiB each).
    /// </summary>
    public static RosterChunk Chunk(IReadOnlyList<(string Key, ulong Revision, SignedRecord Record)> entries, ulong after)
    {
        // With nothing after the asked revision the chunk reports the head, so a reader whose cursor is above it knows
        // the bucket was recreated.
        var chunk = new RosterChunk { Revision = entries.Count == 0 ? 0 : entries.Max(e => e.Revision) };
        if (chunk.Revision > after)
        {
            chunk.Revision = after;
        }
        var bytes = 0;
        foreach (var e in entries.Where(e => e.Revision > after))
        {
            var size = e.Record.CalculateSize();
            if (chunk.Records.Count == ChunkSize || (chunk.Records.Count > 0 && bytes + size > ChunkBytes))
            {
                chunk.More = true;
                break;
            }

            chunk.Records.Add(e.Record);
            chunk.Revision = e.Revision;
            bytes += size;
        }

        return chunk;
    }
}
