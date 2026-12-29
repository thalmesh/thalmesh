using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// The hub role's lease loop: every interval it looks at the scope's hubs, decides (<see cref="HubLeaseDecider"/>),
/// and for a renewal or takeover has the host's agent sign the lease and puts it on every reachable hub. The decider
/// counts the role as held only when every hub that answered accepted the put. Each decision that changes something is logged in one
/// line, so failovers and returns are visible.
/// </summary>
public sealed class HubLeaseLoop
{
    /// <summary>The role the hubs of a scope hold.</summary>
    public const string Role = "hub";

    private readonly HubLeaseDecider decider;
    private readonly IPeerLeases peers;
    private readonly ILeaseSigner signer;
    private readonly Func<IReadOnlyList<string>> hubOrder;
    private readonly Func<PeerLeaseSnapshot, bool> caughtUp;
    private readonly Action<string> log;
    private readonly FailBackGate gate;
    private LeaseAction? last;

    /// <summary>
    /// Creates the loop. hubOrder gives the scope's hubs that are valid nodes allowed the role, most preferred
    /// first; caughtUp tells, for one look at the hubs, whether this hub has caught up with the holder and every hub
    /// that answered (their rosters copied in full since they were last unreachable).
    /// </summary>
    public HubLeaseLoop(
        HubLeaseDecider decider,
        IPeerLeases peers,
        ILeaseSigner signer,
        Func<IReadOnlyList<string>> hubOrder,
        Func<PeerLeaseSnapshot, bool> caughtUp,
        Action<string> log,
        TimeProvider? clock = null,
        TimeSpan? interval = null)
    {
        Interval = interval ?? TimeSpan.FromSeconds(60);
        gate = new FailBackGate(clock ?? TimeProvider.System, Interval);
        this.decider = decider;
        this.peers = peers;
        this.signer = signer;
        this.hubOrder = hubOrder;
        this.caughtUp = caughtUp;
        this.log = log;
    }

    /// <summary>The interval between looks; renewals must come well inside the 10-minute takeover period.</summary>
    public TimeSpan Interval { get; }

    /// <summary>True while this hub holds the role.</summary>
    public bool Holding => decider.Holding;

    /// <summary>One look, decision and (if due) signed put.</summary>
    public async Task<LeaseDecision> RunOnceAsync(CancellationToken ct = default)
    {
        var snapshot = await peers.GetAsync(ct);
        var order = hubOrder();
        gate.OwnApi(snapshot.Reachable.Contains(decider.Self));
        await ProbeAsync(snapshot, order, ct);
        var d = decider.Decide(snapshot.Views, order, snapshot.Reachable, caughtUp(snapshot), gate.Ready);
        if (d.Action is LeaseAction.Renew or LeaseAction.TakeOver)
        {
            SignedRecord lease;
            try
            {
                lease = await signer.SignAsync(Role, d.Epoch, ct);
            }
            catch
            {
                decider.Failed();
                Attempt(d, false);
                throw;
            }

            var tally = await peers.PutAsync(lease, ct);
            decider.Accepted(tally.Accepted, tally.Answered);
            Attempt(d, tally.Answered > 0 && tally.Accepted == tally.Answered);
        }

        if (d.Action != last || d.Action is LeaseAction.TakeOver or LeaseAction.Fence)
        {
            log($"hub role: {d.Action} (epoch {d.Epoch}): {d.Reason}");
            last = d.Action;
        }

        return d;
    }

    private void Attempt(LeaseDecision d, bool reachedAll)
    {
        if (d.FailBack)
        {
            gate.Attempted(reachedAll);
            if (!reachedAll)
            {
                log($"hub role: fail-back did not reach every answering hub; next try in {gate.Backoff.TotalMinutes:0} min or later");
            }
        }
    }

    // A hub ranked above the current holder proves its lease path with a sign round trip each look before it may fail
    // back; the signed record is not put anywhere.
    private async Task ProbeAsync(PeerLeaseSnapshot snapshot, IReadOnlyList<string> order, CancellationToken ct)
    {
        var top = snapshot.Views.Where(v => v.HolderValid).OrderByDescending(v => v.Epoch).FirstOrDefault();
        var self = order.ToList().IndexOf(decider.Self);
        var holder = top is null ? -1 : order.ToList().IndexOf(top.Holder);
        if (decider.Holding || top is null || self < 0 || holder < 0 || self > holder || top.Holder == decider.Self)
        {
            return;
        }

        try
        {
            await signer.SignAsync(Role, top.Epoch + 1, ct);
            gate.Signed(true);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            gate.Signed(false);
            log("hub role: lease.sign round trip failed, no fail-back: " + e.Message);
        }
    }

    /// <summary>Runs until ct is cancelled; a failed look is logged and retried at the next interval.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log("hub role: look failed: " + e.Message);
            }

            try
            {
                await Task.Delay(Interval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
