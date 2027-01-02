using Thalmesh.Agent.Send;

namespace Thalmesh.Agent.Outbox;

/// <summary>
/// The sending half of the node agent: keeps every envelope in the OUTBOX bucket until the addressee's end-to-end
/// ack or its deadline, and publishes it by the rules of <see cref="PassAsync"/>. Durable state is the bucket;
/// publish backoff and kicks are in memory. Thread-safe: every public member takes one gate.
/// </summary>
public sealed partial class OutboxSender(
    OutboxStore store,
    IEnvelopePublisher publisher,
    TimeProvider clock,
    OutboxOptions? options = null,
    IDeliveryEvents? events = null,
    IdempotencyStore? idempotency = null)
{
    private readonly OutboxOptions opts = options ?? new OutboxOptions();
    private readonly IDeliveryEvents sink = events ?? NoDeliveryEvents.Instance;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, OutboxEntry> cache = new(StringComparer.Ordinal);
    private readonly HashSet<string> kick = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlySet<string>> revoked = new(StringComparer.Ordinal);
    private readonly SettledStates settled = new();
    private readonly OutboxCounters counters = new();
    private RetryState? retries;
    private List<string> bad = [];
    private bool loaded;

    private RetryState Retries => retries ??= new RetryState(opts);

    /// <summary>
    /// Adds a new entry; false when its id is already in the outbox (an idempotent repeat). An entry addressed to a
    /// node whose key is revoked now (<see cref="SetRevokedAsync"/>) is dropped at once instead: its sender resolved
    /// the addressee before the roster said so.
    /// </summary>
    public Task<bool> AddAsync(OutboxEntry entry, CancellationToken ct = default) => Locked(
        async () =>
        {
            if (cache.ContainsKey(entry.Key))
            {
                return false;
            }

            if (revoked.TryGetValue(entry.Scope, out var nodes) && nodes.Contains(entry.AddressedTo))
            {
                counters.Dropped++;
                Emit(entry, DeliveryPhase.Dropped, "revoked");
                return true;
            }

            try
            {
                return await store.AddAsync(entry, ct) && cache.TryAdd(entry.Key, entry);
            }
            catch
            {
                // The write may have happened and only its reply got lost: read the bucket again before going on.
                loaded = false;
                throw;
            }
        },
        ct);

    /// <summary>
    /// The nodes of scope whose identity key is revoked now (contracts 1.8), replacing the last set: entries added
    /// for them from now on are dropped. Mail already queued is dropped by <see cref="DropAddressedToAsync"/>.
    /// </summary>
    public Task SetRevokedAsync(string scope, IReadOnlySet<string> nodes, CancellationToken ct = default) => Locked(
        () =>
        {
            revoked[scope] = nodes;
            return Task.FromResult(true);
        },
        ct);

    /// <summary>
    /// Applies an end-to-end ack from node for ids of scope. An id counts only when it is ours and node is its
    /// addressee. Any ack from node is also its sign of life.
    /// Returns how many entries the ack removed.
    /// </summary>
    public Task<int> AckAsync(string scope, string node, IEnumerable<string> ids, CancellationToken ct = default) => Locked(
        async () =>
        {
            var removed = 0;
            foreach (var id in ids)
            {
                if (!cache.TryGetValue(OutboxEntry.KeyOf(scope, id), out var entry) || entry.AddressedTo != node)
                {
                    counters.AcksRefused++;
                    continue;
                }

                await SettleAsync(entry, DeliveryPhase.Acked, string.Empty, ct);
                counters.Acked++;
                removed++;
            }

            await KickLockedAsync(scope, node, ct);
            return removed;
        },
        ct);

    /// <summary>
    /// A sign of life from node in scope (a Body from it, or a new epoch key of it): every unacked entry addressed
    /// to it goes back to the shortest resend interval and is resent at once, paced one per KickEvery.
    /// </summary>
    public Task SignOfLifeAsync(string scope, string node, CancellationToken ct = default) => Locked(
        async () =>
        {
            await KickLockedAsync(scope, node, ct);
            return true;
        },
        ct);

    /// <summary>Drops every entry addressed to node in scope (its key was revoked); returns how many.</summary>
    public Task<int> DropAddressedToAsync(string scope, string node, string reason, CancellationToken ct = default) => Locked(
        async () =>
        {
            var gone = cache.Values.Where(e => e.Scope == scope && e.AddressedTo == node).ToList();
            foreach (var entry in gone)
            {
                counters.Dropped++;
                await SettleAsync(entry, DeliveryPhase.Dropped, reason, ct);
            }

            return gone.Count;
        },
        ct);

    /// <summary>
    /// Takes back an entry that was just added and never published (its send could not be completed); true when it
    /// was removed. A published entry stays.
    /// </summary>
    public Task<bool> WithdrawAsync(string scope, string id, CancellationToken ct = default) => Locked(
        async () =>
        {
            var key = OutboxEntry.KeyOf(scope, id);
            if (!cache.TryGetValue(key, out var entry) || entry.Sent)
            {
                return false;
            }

            await store.RemoveAsync(key, ct);
            cache.Remove(key);
            Retries.Forget(key);
            return true;
        },
        ct);

    /// <summary>A snapshot of every entry in the outbox.</summary>
    public Task<List<OutboxEntry>> EntriesAsync(CancellationToken ct = default) =>
        Locked(() => Task.FromResult(cache.Values.ToList()), ct);

    /// <summary>Where one envelope is: in the outbox, recently settled, or unknown.</summary>
    public Task<DeliveryEvent> StateAsync(string scope, string id, CancellationToken ct = default) => Locked(
        () =>
        {
            var key = OutboxEntry.KeyOf(scope, id);
            if (cache.TryGetValue(key, out var e))
            {
                var phase = e.Sent ? DeliveryPhase.Published : DeliveryPhase.Queued;
                return Task.FromResult(new DeliveryEvent(scope, id, phase, e.Sent ? e.LastSentAtMs : e.EnqueuedAtMs, e.Attempts, string.Empty));
            }

            return Task.FromResult(settled.Get(key) ?? new DeliveryEvent(scope, id, DeliveryPhase.Unknown, 0, 0, string.Empty));
        },
        ct);

    /// <summary>A snapshot for status output.</summary>
    public Task<OutboxStatus> StatusAsync(CancellationToken ct = default) => Locked(
        () =>
        {
            var scopes = cache.Values.GroupBy(e => e.Scope).ToDictionary(
                g => g.Key,
                g => new ScopeDepth(g.Count(), g.Min(e => e.EnqueuedAtMs), g.Count(e => Retries.Tries(e.Key) > 0)));
            return Task.FromResult(new OutboxStatus(
                cache.Count,
                cache.Values.Count(e => !e.Sent),
                cache.Values.Count(e => e.Sent),
                [.. Retries.Retrying],
                bad,
                scopes,
                counters.Copy()));
        },
        ct);

    private async Task<T> Locked<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task KickLockedAsync(string scope, string node, CancellationToken ct)
    {
        foreach (var entry in cache.Values.Where(e => e.Scope == scope && e.Sent && !e.Once && e.AddressedTo == node).ToList())
        {
            await SaveAsync(entry with { Resends = 0 }, ct);
            if (kick.Add(entry.Key))
            {
                counters.Kicked++;
            }
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (loaded)
        {
            return;
        }

        var (entries, badKeys) = await store.LoadAllAsync(ct);
        foreach (var entry in entries)
        {
            cache[entry.Key] = entry;
        }

        bad = badKeys;
        loaded = true;
    }

    private async Task SettleAsync(OutboxEntry entry, DeliveryPhase phase, string reason, CancellationToken ct)
    {
        // Only an acked message keeps its key: a repeat of one given up must send. The key goes first, so a crash in
        // between leaves the entry, which puts the key back at start and gives it up again.
        if (phase is not DeliveryPhase.Acked && entry.IdemHash is { } hash && idempotency is not null)
        {
            await idempotency.ForgetAsync(entry.Scope, hash, Convert.FromHexString(entry.Id), ct);
        }

        // An acked message keeps its key, also when the send that filed it never got to write it (a lost store reply).
        if (phase is DeliveryPhase.Acked && entry.IdemHash is { } acked && idempotency is not null)
        {
            await idempotency.KeepAsync(entry.Scope, acked, Convert.FromHexString(entry.Id), entry.Seq, ct);
        }

        await store.RemoveAsync(entry.Key, ct);
        cache.Remove(entry.Key);
        kick.Remove(entry.Key);
        Retries.Forget(entry.Key);
        Emit(entry, phase, reason);
    }

    private void Emit(OutboxEntry entry, DeliveryPhase phase, string reason)
    {
        var change = new DeliveryEvent(entry.Scope, entry.Id, phase, clock.GetUtcNow().ToUnixTimeMilliseconds(), entry.Attempts, reason);
        if (phase is not DeliveryPhase.Published)
        {
            settled.Add(entry.Key, change);
        }

        sink.OnChange(change);
    }

    private async Task SaveAsync(OutboxEntry entry, CancellationToken ct)
    {
        await store.SaveAsync(entry, ct);
        cache[entry.Key] = entry;
    }
}
