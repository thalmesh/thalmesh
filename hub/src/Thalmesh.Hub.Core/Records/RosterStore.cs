using Google.Protobuf;
using NATS.Client.KeyValueStore;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The ROSTER bucket in the hub-only account, mirrored in a <see cref="RosterBook"/>. Only the hub service writes it,
/// and only records that pass the checks on the record alone; storage is monotone and nothing is ever deleted. This
/// store is the single owner of the in-memory roster: every access holds its lock, and the states it hands out are
/// frozen, so the API server and the reconciler can use it at the same time.
/// </summary>
public sealed class RosterStore
{
    private readonly INatsKVStore kv;
    private readonly IRecordVerifier verifier;
    private RosterBook book;
    private volatile bool loaded;
    private volatile HashSet<string> signers = [];
    private volatile RosterState published;
    private volatile IReadOnlyList<(string Key, ulong Revision, SignedRecord Record)> publishedEntries = [];
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Creates a store on the ROSTER bucket, anchored at the verifier's scope root.</summary>
    public RosterStore(INatsKVStore kv, IRecordVerifier verifier)
    {
        this.kv = kv;
        this.verifier = verifier;
        book = new RosterBook(verifier);
        published = verifier.NewState();
    }

    /// <summary>The roster as of the last change, safe to read from any thread (for the host-wide user check).</summary>
    public RosterState Published => published;

    /// <summary>
    /// All current records with their revisions, oldest revision first: the snapshot published after the last change,
    /// read without the write lock once the store is loaded (roster.get never waits on a put).
    /// </summary>
    public async Task<IReadOnlyList<(string Key, ulong Revision, SignedRecord Record)>> EntriesAsync(CancellationToken ct = default)
    {
        if (loaded)
        {
            return publishedEntries;
        }

        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            return book.Entries;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The decoded current roster.</summary>
    public async Task<RosterState> StateAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            return book.State;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Hex key ids that may sign something here: the root, stored admins and every stored node record's key, conflicts
    /// included. Read without the write
    /// lock for the cheap checks; replaced as a whole after every change.
    /// </summary>
    public IReadOnlySet<string> KnownSigners => signers;

    /// <summary>True when the same record is already stored (a cheap check before a full put, for copying).</summary>
    public async Task<bool> HoldsAsync(SignedRecord record, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            return book.Holds(record);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Verifies a record and stores it when it wins; returns the verdict and what happened.</summary>
    public async Task<(VerifyResult Verdict, PutOutcome Outcome)> PutAsync(SignedRecord record, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            var (verdict, outcome) = book.Check(record);
            if (verdict.Ok && outcome == PutOutcome.Stored)
            {
                var revision = await kv.PutAsync(verdict.Key, record.ToByteArray(), cancellationToken: ct);
                book.Set(verdict.Key, revision, record);
                RefreshSigners();
            }

            return (verdict, outcome);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Reloads the book from the bucket (at start, or after a watch gap).</summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            loaded = false;
            await LoadAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (loaded)
        {
            return;
        }

        var fresh = new List<(string, ulong, SignedRecord)>();
        await foreach (var key in kv.GetKeysAsync(cancellationToken: ct))
        {
            try
            {
                var e = await kv.GetEntryAsync<byte[]>(key, cancellationToken: ct);
                if (e.Value is { Length: > 0 } v)
                {
                    fresh.Add((key, e.Revision, SignedRecord.Parser.ParseFrom(v)));
                }
            }
            catch (Exception ex) when (ex is NatsKVKeyDeletedException or NatsKVKeyNotFoundException or InvalidProtocolBufferException)
            {
            }
        }

        var b = new RosterBook(verifier);
        foreach (var (key, rev, rec) in fresh)
        {
            b.Set(key, rev, rec);
        }

        book = b;
        RefreshSigners();
        loaded = true; // after the snapshot is published, for the lock-free readers
    }

    private void RefreshSigners()
    {
        var s = book.State;
        publishedEntries = book.Entries;
        published = s;
        signers = SignersOf(s, verifier.RootKeyId);
    }

    /// <summary>The known signers of a state: the root, stored admin keys and every stored node record's key.</summary>
    public static HashSet<string> SignersOf(RosterState s, string rootKeyId)
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { rootKeyId };
        set.UnionWith(s.Admins.Keys);
        set.UnionWith(s.NodeKeys); // every stored NodeRecord's key, conflicts too (3.3)
        return set;
    }
}
