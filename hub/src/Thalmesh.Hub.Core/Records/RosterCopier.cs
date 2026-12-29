using System.Collections.Concurrent;
using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Hub-to-hub roster copy (contract 3.3): every interval the hub service reads roster.get as a client from every other
/// hub of the scope over the peer path and puts each record through the normal put rules, so the stores converge on
/// the union of what every hub holds. Each chunk is checked and stored as it arrives (no total count fails a refresh),
/// the scope and admin records of a chunk first, then its revocations; a record that cannot be written is counted and
/// the copy goes on, and a refresh with failed writes reads the peer once more for its revocations only. A peer
/// refresh stops after 2048 chunks or 10 minutes and resumes from where it stopped. A peer is read from its last
/// revision, from the start every 30th round, when its bucket was recreated (it reports a head below the cursor), and
/// when the known signers changed after records were refused. Limit: a recreated bucket whose new head already passed
/// the cursor is not seen as recreated; its lower revisions are read at the next full round (at most 30 rounds later),
/// as RosterChunk carries no bucket generation.
/// </summary>
public sealed class RosterCopier
{
    /// <summary>The most chunks one peer refresh reads.</summary>
    public const int MaxChunks = 2048;

    /// <summary>The longest one peer refresh runs.</summary>
    public static readonly TimeSpan MaxRefresh = TimeSpan.FromMinutes(10);

    private const int FullEvery = 30;
    private readonly string scope;
    private readonly IPeerRequests links;
    private readonly TimeProvider clock;
    private readonly Action<string> log;
    private readonly CopyPutter putter;
    private readonly Dictionary<string, ulong> cursors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> upToDate = new(StringComparer.Ordinal); // read by the lease loop
    private long rounds;

    /// <summary>Creates the copier for one scope; own is the hub service's connection (for roster.watch).</summary>
    public RosterCopier(string scope, IPeerRequests links, RosterStore roster, INatsConnection own, TimeProvider clock, Action<string> log)
    {
        this.scope = scope;
        this.links = links;
        this.clock = clock;
        this.log = log;
        putter = new CopyPutter(scope, roster, own, Counters, log);
    }

    /// <summary>What the copy did since start.</summary>
    public CopyCounters Counters { get; } = new();

    /// <summary>The interval between refreshes.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// True when this hub has caught up with every one of these hubs: its latest refresh read each of them to the end
    /// (a hub that was unreachable or read only in part since then has to be read in full again). This hub itself
    /// counts as caught up with itself.
    /// </summary>
    public bool CaughtUpWith(IEnumerable<string> hubs) =>
        hubs.Where(h => h != links.Self).All(h => upToDate.GetValueOrDefault(h));

    /// <summary>One refresh from every other hub of the scope.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (putter.SignersChanged())
        {
            cursors.Clear(); // refused records may pass now: offer everything again
        }

        var full = rounds++ % FullEvery == 0;
        var targets = links.Targets().Where(t => t.Hub != links.Self).ToList();
        foreach (var gone in upToDate.Keys.Where(h => targets.All(t => t.Hub != h)).ToList())
        {
            upToDate.TryRemove(gone, out _);
            cursors.Remove(gone);
        }

        foreach (var (hub, conns) in targets)
        {
            upToDate[hub] = false; // until this read says otherwise (also when it throws)
            upToDate[hub] = await CopyFromAsync(hub, conns, full ? 0 : cursors.GetValueOrDefault(hub), ct);
        }
    }

    /// <summary>Refreshes every interval until ct is cancelled; a failed refresh is logged and retried.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log("roster copy: refresh failed: " + e.Message);
            }

            try
            {
                await Task.Delay(Interval, clock, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    // True when the peer was read to the end with every record written: only then is this hub caught up with it.
    private async Task<bool> CopyFromAsync(string hub, List<INatsConnection> conns, ulong after, CancellationToken ct)
    {
        var progress = new PeerProgress(after);
        var read = await ReadAllAsync(hub, conns, progress, revocationsOnly: false, ct);
        if (progress.Failed > 0)
        {
            // Writes failed (a full bucket): keep the old cursor, so the failed records are offered again, and read the
            // peer once more for its revocations, so those still arrive. A peer longer than the chunk limit that fails a
            // write every round is re-read from the same cursor each round and never counts as caught up, which is the
            // right answer for a store that cannot take its records.
            await ReadAllAsync(hub, conns, new PeerProgress(0), revocationsOnly: true, ct);
        }
        else
        {
            cursors[hub] = progress.After;
        }

        if (progress.Stored > 0)
        {
            log($"roster copy from {hub}: stored {progress.Stored} records ({Counters})");
        }

        return read == PeerRead.Complete && progress.Failed == 0;
    }

    private async Task<PeerRead> ReadAllAsync(string hub, List<INatsConnection> conns, PeerProgress progress, bool revocationsOnly, CancellationToken ct)
    {
        var start = clock.GetTimestamp();
        var reset = false;
        for (var n = 0; ; n++)
        {
            if (n >= MaxChunks || clock.GetElapsedTime(start) >= MaxRefresh)
            {
                Counters.AddCut();
                log($"roster copy from {hub}: stopped after {n} chunks; it goes on from there next time");
                return PeerRead.Partial;
            }

            var (kind, chunk) = await ReadChunkAsync(hub, conns, progress.After, ct);
            if (kind != ChunkRead.Chunk)
            {
                return kind == ChunkRead.Unreachable && n == 0 ? PeerRead.Unreachable : PeerRead.Partial;
            }

            if (chunk!.Records.Count == 0 && chunk.Revision < progress.After && !reset)
            {
                // The peer's head is below the cursor: its bucket was recreated. Read it again from the start, now.
                reset = true;
                progress.After = 0;
                continue;
            }

            await StoreChunkAsync(chunk, progress, revocationsOnly, ct);
            if (!chunk.More)
            {
                return PeerRead.Complete;
            }
        }
    }

    private async Task<(ChunkRead Kind, RosterChunk? Chunk)> ReadChunkAsync(string hub, List<INatsConnection> conns, ulong after, CancellationToken ct)
    {
        var request = new RosterGet { AfterRevision = after }.ToByteArray();
        var reply = await links.RequestAsync(conns, HubApi.RosterGet(scope), request, ct, TimeSpan.FromSeconds(10));
        if (reply is null)
        {
            Counters.AddUnreachable();
            return (ChunkRead.Unreachable, null);
        }

        RosterChunk chunk;
        try
        {
            chunk = RosterChunk.Parser.ParseFrom(reply);
        }
        catch (InvalidProtocolBufferException)
        {
            return Garbage(hub, "not a roster chunk");
        }

        Counters.AddChunk();
        if (chunk.Records.Count > 0 && chunk.Revision <= after)
        {
            return Garbage(hub, "a chunk with records did not move past the asked revision");
        }

        // A hub always holds its ScopeRecord: an empty answer from the start is an error, not an empty roster.
        return after == 0 && chunk.Records.Count == 0 ? Garbage(hub, "an empty roster from the start") : (ChunkRead.Chunk, chunk);
    }

    private (ChunkRead, RosterChunk?) Garbage(string hub, string what)
    {
        Counters.AddGarbage();
        log($"roster copy from {hub}: {what}; trying again next time");
        return (ChunkRead.Garbage, null);
    }

    private async Task StoreChunkAsync(RosterChunk chunk, PeerProgress progress, bool revocationsOnly, CancellationToken ct)
    {
        // Revocations first (after the scope and admin records that name their signers), so a copy cut short or a
        // full bucket still takes the revocations.
        var records = revocationsOnly ? chunk.Records.Where(r => r.Type == RecordType.Revocation) : chunk.Records.OrderBy(Priority);
        foreach (var r in records)
        {
            switch (await putter.PutAsync(r, ct))
            {
                case PutOutcome.Stored:
                    progress.Stored++;
                    break;
                case null:
                    progress.Failed++;
                    break;
            }
        }

        progress.After = chunk.Revision;
    }

    private static int Priority(SignedRecord r) => r.Type switch
    {
        RecordType.Scope or RecordType.Admin => 0,
        RecordType.Revocation => 1,
        _ => 2,
    };
}
