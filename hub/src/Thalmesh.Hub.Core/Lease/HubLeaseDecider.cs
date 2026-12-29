namespace Thalmesh.Hub.Lease;

/// <summary>
/// Lease and epoch fencing for the hub role between a scope's independent hubs, lined up with the LEASE store's rules
/// (contract 3.3): a first lease is epoch 1, a renewal keeps the epoch, a takeover is exactly epoch + 1 and is accepted
/// after 10 minutes without renewal, at once when the holder is no longer a valid hub, or at once when the taker is
/// more preferred than the holder (fail-back). Each hub service looks at the leases the reachable hubs report:
/// <list type="bullet">
/// <item>The current lease is the highest epoch; an equal epoch goes to the holder ranked higher in the hub order, and
/// the same holder and epoch to the latest renewal.</item>
/// <item>The holder always renews; it never yields. A hub that acted as holder but is not current (it reads a higher
/// epoch) fences itself at once.</item>
/// <item>A hub ranked above the holder takes the role back itself (epoch + 1, while the holder's lease is fresh) once
/// it is caught up and its own lease path has proven itself (fail-back ready: a fresh lease.sign round trip, its own
/// hub API up for a full interval, no backoff). The takeover is the readiness proof: a hub that cannot sign or whose
/// puts are refused cannot take over, so the role stays put.</item>
/// <item>A hub ranked below the holder takes over (epoch + 1) only when the lease went unrenewed for the takeover
/// period on its own monotonic clock, or at once when the holder is not in the hub order, and waits one more period
/// for a more preferred reachable hub first. The hub order is the scope's hubs that are valid nodes allowed the role,
/// the store's own rule.</item>
/// <item>With no lease in sight, epoch 1 is proposed: by the most preferred hub once every hub has answered, by any
/// hub after the takeover period. A node outside the hub order never takes the role.</item>
/// </list>
/// The holder counts as holding only after a put was accepted (<see cref="Accepted"/>). Correctness of the mail never
/// rests on the lease: outboxes resend, receivers dedup.
/// </summary>
public sealed class HubLeaseDecider
{
    private readonly string self;
    private readonly TimeProvider clock;
    private readonly TimeSpan takeover;
    private readonly long started;
    private LeaseView? lastSeen;
    private long lastChange;
    private LeaseDecision? proposed;

    /// <summary>Creates a decider for this hub's node id.</summary>
    public HubLeaseDecider(string self, TimeProvider clock, TimeSpan takeover)
    {
        this.self = self;
        this.clock = clock;
        this.takeover = takeover;
        started = lastChange = clock.GetTimestamp();
    }

    /// <summary>This hub's node id.</summary>
    public string Self => self;

    /// <summary>True while this hub holds the role: after an accepted Renew or TakeOver, until a Fence or a refusal.</summary>
    public bool Holding { get; private set; }

    /// <summary>
    /// Decides from the leases the reachable hubs report, the hub order (most preferred first), which hubs answered at
    /// all, whether this hub is caught up, and whether its own lease path has proven itself for a fail-back.
    /// </summary>
    public LeaseDecision Decide(IReadOnlyList<LeaseView> seen, IReadOnlyList<string> hubOrder, IReadOnlySet<string> reachable, bool caughtUp, bool failBackReady = false)
    {
        var current = Current(seen, hubOrder);
        Observe(current);
        LeaseDecision d;
        if (Rank(hubOrder, self) == int.MaxValue)
        {
            d = new LeaseDecision(Holding ? LeaseAction.Fence : LeaseAction.StandBy, 0, "this node is not one of the scope's valid hubs");
        }
        else
        {
            d = current is null ? NoLease(hubOrder, reachable) : WithLease(current, hubOrder, reachable, caughtUp, failBackReady);
        }

        if (d.Action == LeaseAction.Fence)
        {
            Holding = false;
        }

        proposed = d;
        return d;
    }

    /// <summary>
    /// Reports the put of the last Renew or TakeOver: the role is held only when every hub it was put to accepted.
    /// </summary>
    public void Accepted(int accepted, int attempted)
    {
        if (proposed?.Action is LeaseAction.Renew or LeaseAction.TakeOver)
        {
            Holding = attempted > 0 && accepted == attempted;
        }
    }

    /// <summary>Reports that the put could not be made (e.g. signing failed): the role is not held.</summary>
    public void Failed() => Holding = false;

    private static LeaseView? Current(IReadOnlyList<LeaseView> seen, IReadOnlyList<string> order) =>
        seen.OrderByDescending(l => l.Epoch).ThenBy(l => Rank(order, l.Holder)).ThenByDescending(l => l.RenewedAtUnixMs).FirstOrDefault();

    private static int Rank(IReadOnlyList<string> order, string node)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == node)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private void Observe(LeaseView? current)
    {
        if (current != lastSeen)
        {
            lastSeen = current;
            lastChange = clock.GetTimestamp();
        }
    }

    private bool Elapsed(long since) => clock.GetElapsedTime(since) >= takeover;

    private long TicksOf(TimeSpan span) => (long)(span.TotalSeconds * clock.TimestampFrequency);

    private LeaseDecision NoLease(IReadOnlyList<string> order, IReadOnlySet<string> reachable)
    {
        var everyoneAnswered = order.All(h => h == self || reachable.Contains(h));
        if ((Rank(order, self) == 0 && everyoneAnswered) || Elapsed(started))
        {
            return new(LeaseAction.TakeOver, 1, "no lease anywhere; taking the role with epoch 1");
        }

        return new(LeaseAction.StandBy, 0, "no lease in sight; waiting for every hub to answer or the takeover period");
    }

    private LeaseDecision WithLease(LeaseView cur, IReadOnlyList<string> order, IReadOnlySet<string> reachable, bool caughtUp, bool failBackReady)
    {
        var selfRank = Rank(order, self);
        var holderRank = cur.HolderValid ? Rank(order, cur.Holder) : int.MaxValue;
        if (cur.Holder == self && cur.HolderValid)
        {
            return new(LeaseAction.Renew, cur.Epoch, "holder"); // the holder never yields
        }

        if (Holding)
        {
            return new(LeaseAction.Fence, 0, $"{cur.Holder} holds epoch {cur.Epoch}; stopping at once");
        }

        var gone = holderRank == int.MaxValue;
        var stale = gone || Elapsed(lastChange);
        if (!gone && selfRank < holderRank)
        {
            return MorePreferred(cur, stale, caughtUp, failBackReady && reachable.Contains(cur.Holder));
        }

        if (gone && !caughtUp && selfRank == 0)
        {
            return new(LeaseAction.StandBy, 0, "preferred hub is back; catching up before taking the role");
        }

        // A more preferred reachable hub takes it; the others wait one more period in case it never does.
        var betterUp = order.Take(selfRank).Any(h => h != cur.Holder && reachable.Contains(h));
        if (stale && betterUp && !Elapsed(lastChange + TicksOf(takeover)))
        {
            return new(LeaseAction.StandBy, 0, "a more preferred hub may take the role");
        }

        return stale ? TakeOverStale(cur, gone) : new(LeaseAction.StandBy, 0, $"{cur.Holder} holds the role");
    }

    // failBackReady arrives false while the holder did not answer this look: a fail-back over a live holder needs its
    // roster copied, and a silent holder may be live (one timed-out lease.get must not let this hub fail back uncopied).
    private LeaseDecision MorePreferred(LeaseView cur, bool stale, bool caughtUp, bool failBackReady)
    {
        if (!caughtUp)
        {
            return new(LeaseAction.StandBy, 0, "preferred hub is back; catching up before taking the role");
        }

        if (stale)
        {
            return TakeOverStale(cur, gone: false);
        }

        return failBackReady
            ? new(LeaseAction.TakeOver, cur.Epoch + 1, $"fail-back: more preferred than {cur.Holder}", FailBack: true)
            : new(LeaseAction.StandBy, 0, $"{cur.Holder} holds the role; fail-back waits until this hub's lease path is proven");
    }

    private LeaseDecision TakeOverStale(LeaseView cur, bool gone) =>
        new(LeaseAction.TakeOver, cur.Epoch + 1, gone ? $"the lease of {cur.Holder} is void" : $"{cur.Holder} did not renew for {takeover.TotalMinutes:0} min");
}
