using Thalmesh.Messaging;
using Thalmesh.Messaging.Rules;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Receive;

/// <summary>Lane order, delivery to LOCAL_IN, restart recovery and the periodic tick of <see cref="MailReceiver"/>.</summary>
public sealed partial class MailReceiver
{
    // How often mail of a sender that is missing from the roster is looked at again, to drop what expired or was revoked.
    private const long MissingSenderCheckMs = 60_000;

    private readonly Dictionary<string, LaneState> laneStates = new(StringComparer.Ordinal);
    private readonly HashSet<string> unorderedRetry = new(StringComparer.Ordinal);
    private bool loaded;
    private long nextMissingSenderCheckMs;

    /// <summary>
    /// Run about once a second: releases what a gap held back once its wait is over (skipping the missing seqs),
    /// delivers every lane from its head, retries unordered deliveries LOCAL_IN refused, and sends due acks. Mail of
    /// a sender that is missing from the roster is looked at once a minute, and at once when the sender is back.
    /// </summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            var checkMissing = now >= nextMissingSenderCheckMs;
            if (checkMissing)
            {
                nextMissingSenderCheckMs = now + MissingSenderCheckMs;
            }

            foreach (var lane in laneStates.Values)
            {
                if (lane.Waiting.Count > 0 && !TracksLink)
                {
                    lane.Release(lane.Tracker.Tick(now));
                }

                if (checkMissing || !SenderMissing(lane.Scope, lane.Node))
                {
                    await DrainAsync(lane, ct);
                }
            }

            foreach (var key in unorderedRetry.ToList())
            {
                var parts = key.Split('.');
                if (checkMissing || !SenderMissing(parts[0], parts[1]))
                {
                    await DeliverUnorderedAsync(key, ct);
                }
            }
        }
        finally
        {
            gate.Release();
        }

        await acks.FlushAsync(ct: ct);
    }

    /// <summary>Sends every queued e2e ack now; the puller calls it before it acks the mailbox messages.</summary>
    public Task FlushAcksAsync(CancellationToken ct = default) => acks.FlushAsync(force: true, ct);

    private async Task<LaneState> LaneAsync(string scope, string node, string lane, CancellationToken ct)
    {
        var key = LaneStore.Key(scope, node, lane);
        if (!laneStates.TryGetValue(key, out var state))
        {
            state = new LaneState(scope, node, lane, (await lanes.GetAsync(key, ct)).Floor);
            laneStates[key] = state;
        }

        return state;
    }

    private async Task PlaceAsync(LaneState? lane, string key, InboxRecord record, long arrivedMs, CancellationToken ct)
    {
        if (lane is null)
        {
            await DeliverUnorderedAsync(key, ct);
            return;
        }

        lane.Offer(record.Seq, key, record.DeadlineMs, arrivedMs);
        await DrainAsync(lane, ct);
    }

    // Delivers a lane strictly from its head and stops at the first refusal. Per step: publish to LOCAL_IN, then save
    // the floor, then mark the INBOX record delivered; a crash between any two is repaired by LoadAsync.
    private async Task DrainAsync(LaneState lane, CancellationToken ct)
    {
        while (lane.Ready.TryPeek(out var step))
        {
            if (step.Skip is { } skip)
            {
                await lanes.SaveAsync(lane.Key, skip.To, [skip], ct);
                Counters.Skipped += (long)(skip.To - skip.From + 1);
                lane.Ready.Dequeue();
                continue;
            }

            var record = await inbox.GetAsync(step.Key!, ct);
            if (record is { Delivered: false } && !await DeliverOneAsync(step.Key!, record, ct))
            {
                return;
            }

            await lanes.SaveAsync(lane.Key, step.Seq, [], ct);
            if (record is { Delivered: false })
            {
                await inbox.MarkDeliveredAsync(step.Key!, record, ct);
            }

            lane.Ready.Dequeue();
        }
    }

    private async Task DeliverUnorderedAsync(string key, CancellationToken ct)
    {
        var record = await inbox.GetAsync(key, ct);
        if (record is { Delivered: false } && !await DeliverOneAsync(key, record, ct))
        {
            unorderedRetry.Add(key);
            return;
        }

        if (record is { Delivered: false })
        {
            await inbox.MarkDeliveredAsync(key, record, ct);
        }

        unorderedRetry.Remove(key);
    }

    private bool SenderMissing(string scope, string node) => rosters.For(scope) is { } roster && roster.Node(node) is null;

    // Hands one filed Body to LOCAL_IN. Returns true when it is settled: delivered, or not to be delivered because it
    // expired meanwhile, its sender was revoked or enrolled again with another key since (contracts 1.8; rule 4 would
    // refuse the old key's signature now), or its kind is unknown here (rule 10). False when LOCAL_IN refused it, or
    // while its sender is missing without being revoked (contracts 2.5): the lane then waits, and it holds only that
    // sender's mail.
    private async Task<bool> DeliverOneAsync(string key, InboxRecord record, CancellationToken ct)
    {
        var parts = key.Split('.');
        var body = Body.Parser.ParseFrom(record.Body);
        if (clock.GetUtcNow().ToUnixTimeMilliseconds() > record.DeadlineMs + ReceiverRules.SkewMs)
        {
            Counters.Drop("expired before delivery");
            return true;
        }

        var roster = rosters.For(parts[0]);
        if (roster?.Node(parts[1]) is not { } sender)
        {
            // A record without a key id cannot be told from one of a revoked sender.
            if (roster is not null && record.SignerKeyId is not null && !roster.IsRevoked(record.SignerKeyId))
            {
                return false;
            }

            Counters.Drop("sender revoked before delivery");
            return true;
        }

        if (record.SignerKeyId is not null && record.SignerKeyId != sender.IdentityKeyId)
        {
            Counters.Drop("sender's key replaced before delivery");
            return true;
        }

        if (!KnownKind(body))
        {
            Counters.UnknownKinds++;
            return true;
        }

        if (!await delivery.DeliverAsync(parts[0], record.Kind, parts[1], record.SignerKeyId ?? string.Empty, parts[2], record.Body, ct))
        {
            return false;
        }

        Counters.Delivered++;
        return true;
    }

    private static bool KnownKind(Body body)
    {
        try
        {
            return Kinds.Parse(body.Kind, body.Payload) is not null;
        }
        catch (Google.Protobuf.InvalidProtocolBufferException)
        {
            return false;
        }
    }

    // Drops what is held in memory, so that the next call rebuilds it from INBOX and LANES.
    private void Forget()
    {
        laneStates.Clear();
        unorderedRetry.Clear();
        loaded = false;
    }

    // After a restart or a failed filing: filed but undelivered Bodies at or below a lane's saved floor were released
    // earlier and go to the head of the lane, in seq order; the others go back into the tracker, whose result is applied.
    // Recovery counts as done only when it completed, so a storage error retries it on the next call.
    private async Task LoadAsync(CancellationToken ct)
    {
        if (loaded)
        {
            return;
        }

        try
        {
            foreach (var (key, record) in (await inbox.UndeliveredAsync(ct)).OrderBy(r => r.Record.Seq))
            {
                var parts = key.Split('.');
                if (parts.Length != 3 || record.Seq == 0)
                {
                    unorderedRetry.Add(key);
                    continue;
                }

                var lane = await LaneAsync(parts[0], parts[1], record.Lane, ct);
                if (record.Seq <= lane.Tracker.Floor)
                {
                    lane.Ready.Enqueue(new ReadyStep(record.Seq, key, null));
                    continue;
                }

                // The time this agent did not run does not count. A reload while it runs keeps the filing time,
                // unless the waits of the scope were started anew since.
                var since = !TracksLink ? record.FiledAtMs
                    : restartedAt.TryGetValue(lane.Scope, out var again) ? Math.Max(record.FiledAtMs, again)
                    : clock.GetUtcNow().ToUnixTimeMilliseconds();
                lane.Offer(record.Seq, key, record.DeadlineMs, since);
            }
        }
        catch
        {
            Forget();
            throw;
        }

        loaded = true;
    }
}
