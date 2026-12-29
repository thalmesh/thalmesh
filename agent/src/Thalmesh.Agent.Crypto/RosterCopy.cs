using Google.Protobuf;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// This node's copy of each scope's roster, in the AGENT-account bucket ROSTER_&lt;scope&gt; (contracts 1.5, 3.3).
/// Storage is monotone: a record is stored when it passes the checks on the record alone (<see cref="RecordCheck"/>)
/// and is never replaced by another (except a claim by its signer's higher one for the same host and role), so the order records arrive in changes only timing, never the end state; which
/// records count is decided by the identity library's loader over everything stored. A batch is checked in passes, so
/// a record whose signer is named by a record later in the same batch is still stored. Offers of one scope run one
/// at a time. Two bounds apply on top: records signed by a key with a counting root revocation are refused, and the
/// ones that key signed itself are purged; an admin key may make the copy keep at most 1024 NodeRecords, 1024
/// RevocationRecords and 1024 SchedulerClaims (<see cref="SignerCap"/>). A record that cannot be written (bucket full, I/O) is logged and the
/// batch goes on, revocations first, so a full copy still takes the root revocation that lets it purge.
/// The copy is the roster source of <see cref="IdentityRosters"/>.
/// </summary>
public sealed partial class RosterCopy(IReadOnlyDictionary<string, RootKey> roots, IReadOnlyDictionary<string, IKvBucket> buckets, TimeProvider clock, Action<string>? warn = null) : IRosterSource
{
    private readonly Dictionary<string, Dictionary<string, SignedRecord>> copies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> gates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CopyState> states = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private long signerCapRefusals;
    private long writeFailures;

    /// <inheritdoc/>
    public IReadOnlyList<SignedRecord> Records(string scope)
    {
        lock (gate)
        {
            return copies.TryGetValue(scope, out var copy) ? [.. copy.Values] : [];
        }
    }

    /// <summary>
    /// Offers records from a hub; returns how many changes it made to the copy: records stored, plus epoch records
    /// pruned (a change the roster must be reloaded for, too).
    /// </summary>
    public async Task<int> OfferAsync(string scope, IReadOnlyList<SignedRecord> offered, CancellationToken ct = default)
    {
        if (!roots.TryGetValue(scope, out var root) || offered.Count == 0)
        {
            return 0;
        }

        // The evaluated state is cached per scope and updated per stored record (contracts 3.3); only a stored root
        // revocation, or a NodeRecord one targets, evaluates the stored set again, and a purge rebuilds it.
        var scopeGate = GateOf(scope);
        await scopeGate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            var state = StateOf(scope, root, now);
            state.Settle(Records(scope), now);
            var changes = 0;
            var pending = offered.Where(r => RosterRecordKey.Of(r) is not null && !Settled(scope, r)).ToList();
            for (var progress = true; progress && pending.Count > 0;)
            {
                var passing = pending.Where(r => RecordCheck.Passes(r, root, state.Named, now))
                    .OrderBy(r => r.Type == RecordType.Revocation ? 0 : 1)
                    .ToList();
                foreach (var record in passing)
                {
                    changes += await StoreCappedAsync(scope, record, state, ct) ? 1 : 0;
                }

                state.Settle(Records(scope), now);
                pending = [.. pending.Except(passing)];
                progress = passing.Count > 0;
            }

            var purged = await PurgeRootRevokedAsync(scope, state, ct) + await PruneEpochsAsync(scope, root, state, now, ct);
            if (purged > 0)
            {
                SetState(scope, CopyState.Build(root, Records(scope), now, purgeDue: state.PurgeDue));
            }

            return changes + purged;
        }
        finally
        {
            scopeGate.Release();
        }
    }

    /// <summary>The cached state of scope, if built (for tests).</summary>
    internal CopyState? CachedState(string scope)
    {
        lock (gate)
        {
            return states.GetValueOrDefault(scope);
        }
    }

    private CopyState StateOf(string scope, RootKey root, long now)
    {
        lock (gate)
        {
            if (states.TryGetValue(scope, out var state))
            {
                return state;
            }
        }

        var built = CopyState.Build(root, Records(scope), now, purgeDue: true);
        SetState(scope, built);
        return built;
    }

    private void SetState(string scope, CopyState state)
    {
        lock (gate)
        {
            states[scope] = state;
        }
    }

    // Whether the copy needs nothing from record: its key is held by the same record or by one it does not replace.
    private bool Settled(string scope, SignedRecord record) =>
        Held(scope, record.Key()) is { } stored && !RosterRecordKey.Replaces(record, stored);

    private SignedRecord? Held(string scope, string key)
    {
        lock (gate)
        {
            return copies.TryGetValue(scope, out var copy) ? copy.GetValueOrDefault(key) : null;
        }
    }

    /// <summary>Writes to the bucket that failed (and were skipped), since start.</summary>
    public long WriteFailures => Interlocked.Read(ref writeFailures);

    /// <summary>Records refused because their signer reached its bound (reason signer_cap), since start.</summary>
    public long SignerCapRefusals => Interlocked.Read(ref signerCapRefusals);

    private async Task<bool> StoreCappedAsync(string scope, SignedRecord record, CopyState state, CancellationToken ct)
    {
        if (Settled(scope, record))
        {
            return false;
        }

        // A claim that replaces its signer's lower one takes no new place.
        var replaces = Held(scope, record.Key()) is not null;
        if (!replaces && !state.Cap.TryTake(record))
        {
            Interlocked.Increment(ref signerCapRefusals);
            warn?.Invoke("ROSTER_" + scope + ": " + record.Type + " record refused (signer_cap: its signer holds " + SignerCap.PerType + ")");
            return false;
        }

        var stored = false;
        try
        {
            await TryAsync(scope, "put of a " + record.Type + " record", async () => stored = await StoreAsync(scope, record, ct));
        }
        finally
        {
            if (!stored && !replaces)
            {
                state.Cap.Release(record);
            }
        }

        if (stored)
        {
            state.Added(record, () => Records(scope));
        }

        return stored;
    }

    // Nothing a key with a counting root revocation signed can count again (root revocations are permanent): purge
    // what that key signed itself, never records of other keys that depend on it (a root-revoked admin's nodes keep
    // their epoch records, so a node re-signed by another admin finds them in place). Runs when the root-revoked set
    // changed, and once after start.
    private async Task<int> PurgeRootRevokedAsync(string scope, CopyState state, CancellationToken ct)
    {
        if (!state.PurgeDue)
        {
            return 0;
        }

        var revoked = state.Named.RootRevoked;
        var due = revoked.Count == 0 ? [] : Records(scope).Where(r => revoked.Any(k => NamedKeys.SignedBy(r, k))).ToList();
        var purged = 0;
        foreach (var record in due)
        {
            purged += await TryAsync(scope, "purge", () => PurgeAsync(scope, record.Key(), ct)) ? 1 : 0;
        }

        // A purge that failed is tried again by the next offer.
        state.PurgeDue = purged < due.Count;
        return purged;
    }

    // A write that fails (bucket full, I/O) is logged and the batch goes on; cancellation still ends it.
    private async Task<bool> TryAsync(string scope, string what, Func<Task> write)
    {
        try
        {
            await write();
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Interlocked.Increment(ref writeFailures);
            warn?.Invoke("ROSTER_" + scope + ": " + what + " failed: " + e.Message);
            return false;
        }
    }

    private async Task PurgeAsync(string scope, string key, CancellationToken ct)
    {
        await buckets[scope].PurgeAsync(key, ct);
        lock (gate)
        {
            copies[scope].Remove(key);
        }
    }

    private async Task<bool> StoreAsync(string scope, SignedRecord record, CancellationToken ct)
    {
        if (Settled(scope, record))
        {
            return false;
        }

        var key = record.Key();
        await buckets[scope].PutAsync(key, record.ToByteArray(), ct);
        lock (gate)
        {
            (copies.TryGetValue(scope, out var copy) ? copy : copies[scope] = new(StringComparer.Ordinal))[key] = record;
        }

        return true;
    }

    // A node's own epoch records are the one supersession (contracts 3.3): beyond the newest few, older ones go. The
    // order is evaluation's: the current key first, then the records valid for the node's current identity key by
    // created_at, then the rest; the current key is never pruned. Stored epoch records are never ahead of the clock.
    private async Task<int> PruneEpochsAsync(string scope, RootKey root, CopyState state, long now, CancellationToken ct)
    {
        if (!state.Crowded)
        {
            return 0;
        }

        var all = Records(scope);
        var crowded = all.Where(r => r.Type == RecordType.EpochKey)
            .Select(r => (Record: r, Parsed: EpochKeyRecord.Parser.ParseFrom(r.Record)))
            .GroupBy(e => e.Parsed.NodeId)
            .Where(g => g.Count() > RosterRecordKey.EpochsKept)
            .ToList();
        if (crowded.Count == 0)
        {
            return 0;
        }

        var roster = RosterLoader.Load(root, all, now).Roster;
        var pruned = 0;
        foreach (var node in crowded)
        {
            var hasCurrent = roster.TryGetCurrentEpochKey(node.Key, out var current);
            var identity = roster.TryGetNode(node.Key, out var view) ? view.KeyId : default(Thalmesh.Identity.Keys.KeyId?);
            var ranked = node
                .OrderByDescending(e => hasCurrent && e.Parsed.EpochKeyId.Span.SequenceEqual(current!.EpochKeyId.Span))
                .ThenByDescending(e => identity is { } id && e.Record.Signature.KeyId.Span.SequenceEqual(id.Span))
                .ThenByDescending(e => e.Parsed.CreatedAtUnixMs);
            foreach (var old in ranked.Skip(RosterRecordKey.EpochsKept))
            {
                pruned += await TryAsync(scope, "prune", () => PurgeAsync(scope, old.Record.Key(), ct)) ? 1 : 0;
            }
        }

        return pruned;
    }

    private SemaphoreSlim GateOf(string scope)
    {
        lock (gate)
        {
            return gates.TryGetValue(scope, out var g) ? g : gates[scope] = new SemaphoreSlim(1, 1);
        }
    }
}

