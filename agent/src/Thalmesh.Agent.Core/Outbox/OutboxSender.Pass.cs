namespace Thalmesh.Agent.Outbox;

/// <summary>The send pass of <see cref="OutboxSender"/>.</summary>
public sealed partial class OutboxSender
{
    private readonly SemaphoreSlim passGate = new(1, 1);
    private bool started;
    private readonly ScopeMarks reconnected = new();
    private readonly ScopeMarks resumed = new();
    private DateTimeOffset nextKick;

    /// <summary>
    /// The link to the hubs came back, or moved to another hub: the next pass clears publish backoff and replays every
    /// unacked entry, paced; of one scope when scope is given, else of all.
    /// </summary>
    public void Reconnected(string? scope = null) => reconnected.Add(scope);

    /// <summary>
    /// The link came back to the hub it was on, or this machine woke from sleep: the next pass clears publish backoff,
    /// so mail held by the outage goes out at once, and kicks the resends that fell due meanwhile, paced, as after a
    /// start. Entries that hub stored and that are not due stay as they are: it still has them, and a kicked entry
    /// holds back newer mail of its lane. Of one scope when scope is given, else of all.
    /// </summary>
    public void Resumed(string? scope = null) => resumed.Add(scope);

    /// <summary>
    /// One pass over the outbox, run about once a second:
    /// <list type="bullet">
    /// <item>first pass after a start, a wake or a link that came back: publish backoff is cleared, and resends that
    /// fell due meanwhile are kicked;</item>
    /// <item>after a reconnect: publish backoff is cleared and every unacked entry is kicked, because the hub now
    /// reached may be another one that never stored it;</item>
    /// <item>entries past their deadline expire;</item>
    /// <item>each lane is walked in seq order (lanes by their oldest entry). An entry that is unsent, waits for its
    /// retry, or waits for its kick turn holds its lane for the rest of the pass, so no later seq of the lane reaches
    /// a hub before it and the receiver never skips a seq this node still means to send;</item>
    /// <item>an unacked entry is resent after 10 min, the interval doubling up to 6 h; Once entries are not resent;</item>
    /// <item>kicked resends go one per KickEvery.</item>
    /// </list>
    /// Publishing happens outside the outbox's gate, so a local send is filed and answered while a pass waits on a hub.
    /// </summary>
    public async Task PassAsync(CancellationToken ct = default)
    {
        await passGate.WaitAsync(ct);
        try
        {
            var lanes = await Locked(() => PrepareAsync(ct), ct);
            foreach (var lane in lanes)
            {
                await WalkLaneAsync(lane, ct);
            }
        }
        finally
        {
            passGate.Release();
        }
    }

    private async Task<List<List<string>>> PrepareAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        StartOrReconnect(now);
        await ExpireAsync(now, ct);
        return [.. cache.Values
            .GroupBy(e => e.Scope + "/" + e.Lane, StringComparer.Ordinal)
            .OrderBy(g => g.Min(e => e.EnqueuedAtMs))
            .Select(g => g.OrderBy(e => e.Seq).ThenBy(e => e.EnqueuedAtMs).ThenBy(e => e.Id, StringComparer.Ordinal).Select(e => e.Key).ToList())];
    }

    private async Task WalkLaneAsync(List<string> keys, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            var (step, entry) = await Locked(() => Task.FromResult(Decide(key, clock.GetUtcNow())), ct);
            if (step == PassStep.Hold)
            {
                return;
            }

            if (step == PassStep.Next)
            {
                continue;
            }

            var outcome = await publisher.PublishAsync(entry!.Subject, entry.Id, entry.Envelope, ct);
            if (!await Locked(() => ApplyAsync(key, outcome, step == PassStep.Resend, ct), ct))
            {
                return;
            }
        }
    }

    private (PassStep Step, OutboxEntry? Entry) Decide(string key, DateTimeOffset now)
    {
        if (!cache.TryGetValue(key, out var entry))
        {
            return (PassStep.Next, null);
        }

        if (!entry.Sent)
        {
            return Retries.Waiting(key, now) ? (PassStep.Hold, null) : (PassStep.Send, entry);
        }

        var kicked = kick.Contains(key);
        if (entry.Once || (!kicked && !ResendDue(entry, now)))
        {
            return (PassStep.Next, null);
        }

        if ((kicked && now < nextKick && nextKick - now <= opts.KickEvery) || Retries.Waiting(key, now))
        {
            return (PassStep.Hold, null);
        }

        return (PassStep.Resend, entry);
    }

    // Applies one publish; returns true when the lane may go on (stored, dropped for good, or settled meanwhile).
    private async Task<bool> ApplyAsync(string key, PublishOutcome outcome, bool resend, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!cache.TryGetValue(key, out var entry))
        {
            return true;
        }

        var tried = entry with { Attempts = entry.Attempts + 1 };
        if (outcome != PublishOutcome.Stored)
        {
            counters.Failed++;
            if (outcome == PublishOutcome.Final)
            {
                counters.Dropped++;
                await SettleAsync(tried, DeliveryPhase.Dropped, "refused by the hub", ct);
                return true;
            }

            Retries.Fail(key, now);
            await SaveAsync(tried, ct);
            return false;
        }

        Retries.Forget(key);
        var nowMs = now.ToUnixTimeMilliseconds();
        if (!resend)
        {
            counters.Sent++;
            await SaveAsync(tried with { Sent = true, LastSentAtMs = nowMs }, ct);
            Emit(tried, DeliveryPhase.Published, string.Empty);
            return true;
        }

        counters.Resent++;
        if (kick.Remove(key))
        {
            nextKick = now + opts.KickEvery;
        }

        await SaveAsync(tried with { Resends = entry.Resends + 1, LastSentAtMs = nowMs }, ct);
        return true;
    }

    // Either way round: a send that now lies a whole interval in the future means the clock was set back.
    private bool ResendDue(OutboxEntry entry, DateTimeOffset now) =>
        Math.Abs(now.ToUnixTimeMilliseconds() - entry.LastSentAtMs) >= opts.ResendInterval(entry.Resends).TotalMilliseconds;

    private void StartOrReconnect(DateTimeOffset now)
    {
        var back = resumed.Take();
        if (!started)
        {
            // The first pass covers every scope, so marks set before it are used up with it.
            back = new MarkedScopes(true, new HashSet<string>());
            started = true;
        }

        if (back is not null)
        {
            // A wake (no scope) clears every scope's backoff; a link back of one scope clears only that scope's.
            back.ClearBackoff(Retries);
            foreach (var entry in cache.Values.Where(e => back.Has(e.Scope) && e.Sent && !e.Once && ResendDue(e, now)))
            {
                kick.Add(entry.Key);
            }
        }

        if (reconnected.Take() is { } moved)
        {
            // A hub change of one scope clears and replays only that scope.
            moved.ClearBackoff(Retries);
            foreach (var entry in cache.Values.Where(e => e.Sent && !e.Once && moved.Has(e.Scope)))
            {
                kick.Add(entry.Key);
            }
        }
    }

    private async Task ExpireAsync(DateTimeOffset now, CancellationToken ct)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        foreach (var entry in cache.Values.Where(e => e.DeadlineMs > 0 && nowMs > e.DeadlineMs).ToList())
        {
            counters.Expired++;
            await SettleAsync(entry, DeliveryPhase.Expired, "deadline passed", ct);
        }
    }
}
