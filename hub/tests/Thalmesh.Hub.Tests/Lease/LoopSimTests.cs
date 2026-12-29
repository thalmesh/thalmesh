using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// Three hubs for three hours in production wiring (the real loop, decider and fail-back gate; stand-ins only for the
/// agent and the hubs' LEASE stores, with the store rules). hub-2 holds; hub-1 is more preferred.
/// </summary>
public sealed class LoopSimTests
{
    private static readonly string[] Order = ["hub-1", "hub-2", "hub-3"];

    public enum Preferred
    {
        NoAgent,
        AgentDown,
        SkewRefused,
        Healthy,
    }

    [Theory]
    [InlineData(Preferred.NoAgent)]
    [InlineData(Preferred.AgentDown)]
    [InlineData(Preferred.SkewRefused)]
    public async Task APreferredHubWithoutAWorkingLeasePathNeverMovesTheRole(Preferred hub1)
    {
        var (holders, epoch) = await RunAsync(hub1);
        Assert.Equal(["hub-2"], holders);
        Assert.Equal(5UL, epoch);
    }

    [Fact]
    public async Task AHealthyPreferredHubFailsBackExactlyOnce()
    {
        var (holders, epoch) = await RunAsync(Preferred.Healthy);
        Assert.Equal(["hub-2", "hub-1"], holders);
        Assert.Equal(6UL, epoch);
    }

    private static async Task<(List<string> Holders, ulong Epoch)> RunAsync(Preferred hub1)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(20000));
        var store = new SimStore(clock, refuse: hub1 == Preferred.SkewRefused ? "hub-1" : null);
        var loops = new List<HubLeaseLoop>();
        foreach (var h in Order)
        {
            if (h == "hub-1" && hub1 == Preferred.NoAgent)
            {
                continue; // no local agent: the lease loop never starts (its hub API still answers)
            }

            var signer = new SimSigner(h, clock, down: h == "hub-1" && hub1 == Preferred.AgentDown);
            var decider = new HubLeaseDecider(h, clock, TimeSpan.FromMinutes(10));
            loops.Add(new HubLeaseLoop(decider, store, signer, () => Order, _ => true, _ => { }, clock, TimeSpan.FromMinutes(1)));
        }

        var holders = new List<string> { store.Holder };
        for (var minute = 0; minute < 180; minute++)
        {
            foreach (var loop in loops)
            {
                try
                {
                    await loop.RunOnceAsync();
                }
                catch (InvalidOperationException)
                {
                    // the agent is down: logged by RunAsync in production
                }

                if (holders[^1] != store.Holder)
                {
                    holders.Add(store.Holder);
                }
            }

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        return (holders, store.Epoch);
    }

    private sealed class SimSigner(string node, TimeProvider clock, bool down) : ILeaseSigner
    {
        public Task<SignedRecord> SignAsync(string role, ulong epoch, CancellationToken ct = default)
        {
            if (down)
            {
                throw new InvalidOperationException("agent unreachable");
            }

            var l = new LeaseRecord { Role = role, Epoch = epoch, HolderNode = node, RenewedAtUnixMs = clock.GetUtcNow().ToUnixTimeMilliseconds() };
            return Task.FromResult(new SignedRecord { Type = RecordType.Lease, Record = l.ToByteString() });
        }
    }

    // One LEASE state seen by every hub alike, with the store's rules: renewal at the same epoch, takeover at + 1
    // after 10 minutes or at once by a more preferred holder.
    private sealed class SimStore(TimeProvider clock, string? refuse) : IPeerLeases
    {
        private DateTimeOffset stored = clock.GetUtcNow();

        public string Holder { get; private set; } = "hub-2";

        public ulong Epoch { get; private set; } = 5;

        private long renewed;

        public Task<PeerLeaseSnapshot> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(new PeerLeaseSnapshot([new LeaseView(Holder, Epoch, renewed)], new HashSet<string>(Order)));

        public Task<PutTally> PutAsync(SignedRecord lease, CancellationToken ct = default)
        {
            var l = LeaseRecord.Parser.ParseFrom(lease.Record);
            var now = clock.GetUtcNow();
            var ok = l.HolderNode != refuse && (Renewal(l) || Takeover(l, now));
            if (ok)
            {
                (Holder, Epoch, renewed, stored) = (l.HolderNode, l.Epoch, l.RenewedAtUnixMs, now);
            }

            return Task.FromResult(new PutTally(ok ? Order.Length : 0, Order.Length));
        }

        private bool Renewal(LeaseRecord l) => l.HolderNode == Holder && l.Epoch == Epoch && l.RenewedAtUnixMs > renewed;

        private bool Takeover(LeaseRecord l, DateTimeOffset now) =>
            l.Epoch == Epoch + 1
            && (now - stored >= TimeSpan.FromMinutes(10) || Array.IndexOf(Order, l.HolderNode) < Array.IndexOf(Order, Holder));
    }
}
