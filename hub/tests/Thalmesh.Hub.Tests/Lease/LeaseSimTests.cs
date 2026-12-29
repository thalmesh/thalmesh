using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Lease;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// Three hubs over hours on one fake clock, against a store with the LEASE rules (renew same epoch; takeover + 1 after
/// 10 min, or at once by a more preferred hub). The decider alone; the loop's readiness and backoff are tested with it.
/// </summary>
public sealed class LeaseSimTests
{
    private static readonly string[] Order = ["hub-1", "hub-2", "hub-3"];
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    [Fact]
    public void APreferredHubThatNeverActsCausesNoHolderChange()
    {
        var (holders, epoch) = Run(preferredActs: false);
        Assert.Equal(["hub-2"], holders);
        Assert.Equal(5UL, epoch);
    }

    [Fact]
    public void AHealthyPreferredHubFailsBackExactlyOnce()
    {
        var (holders, epoch) = Run(preferredActs: true);
        Assert.Equal(["hub-2", "hub-1"], holders);
        Assert.Equal(6UL, epoch);
    }

    private static (List<string> Holders, ulong Epoch) Run(bool preferredActs)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(20000));
        var hubs = Order.ToDictionary(h => h, h => new HubLeaseDecider(h, clock, Ten));
        var lease = new LeaseView("hub-2", 5, 0);
        var renewed = clock.GetUtcNow();
        var all = new HashSet<string>(Order);
        var holders = new List<string> { lease.Holder };
        for (var minute = 0; minute < 180; minute++)
        {
            foreach (var h in Order)
            {
                var acts = h != "hub-1" || preferredActs;
                var d = hubs[h].Decide([lease], Order, all, caughtUp: true, failBackReady: acts);
                if (!acts || d.Action is not (LeaseAction.Renew or LeaseAction.TakeOver))
                {
                    continue;
                }

                (lease, renewed, var ok) = Apply(lease, renewed, h, d, clock.GetUtcNow());
                hubs[h].Accepted(ok ? 1 : 0, 1);
                if (holders[^1] != lease.Holder)
                {
                    holders.Add(lease.Holder);
                }
            }

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        return (holders, lease.Epoch);
    }

    private static (LeaseView, DateTimeOffset, bool) Apply(LeaseView cur, DateTimeOffset renewed, string hub, LeaseDecision d, DateTimeOffset now)
    {
        if (d.Action == LeaseAction.Renew && cur.Holder == hub && d.Epoch == cur.Epoch)
        {
            return (cur with { RenewedAtUnixMs = now.ToUnixTimeMilliseconds() }, now, true);
        }

        var preferred = Array.IndexOf(Order, hub) < Array.IndexOf(Order, cur.Holder);
        if (d.Action == LeaseAction.TakeOver && d.Epoch == cur.Epoch + 1 && (now - renewed >= Ten || preferred))
        {
            return (new LeaseView(hub, d.Epoch, now.ToUnixTimeMilliseconds()), now, true);
        }

        return (cur, renewed, false);
    }
}
