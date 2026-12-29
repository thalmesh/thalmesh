using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>The hub-role lease loop with stand-ins for the peers and the agent, covering what counts as holding the role.</summary>
public sealed class HubLeaseLoopTests
{
    private static readonly string[] Order = ["hub-1", "hub-2"];

    [Fact]
    public async Task TakesTheRoleRenewsItAndHoldsOnlyWhatWasAccepted()
    {
        var peers = new FakePeers();
        var signer = new FakeSigner("hub-1");
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(20000));
        var logs = new List<string>();
        var loop = new HubLeaseLoop(new HubLeaseDecider("hub-1", clock, TimeSpan.FromMinutes(10)), peers, signer, () => Order, _ => true, logs.Add);

        var first = await loop.RunOnceAsync();
        Assert.Equal((LeaseAction.TakeOver, 1UL), (first.Action, first.Epoch));
        Assert.True(loop.Holding);
        Assert.Equal([("hub", 1UL)], signer.Asked);

        var renew = await loop.RunOnceAsync();
        Assert.Equal((LeaseAction.Renew, 1UL), (renew.Action, renew.Epoch));

        peers.Accept = false;
        await loop.RunOnceAsync();
        Assert.False(loop.Holding);
        Assert.Contains(logs, l => l.Contains("TakeOver", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARefusedOrFailedPutIsNotHolding()
    {
        var peers = new FakePeers();
        var signer = new FakeSigner("hub-1");
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(20000));
        var loop = new HubLeaseLoop(new HubLeaseDecider("hub-1", clock, TimeSpan.FromMinutes(10)), peers, signer, () => Order, _ => true, _ => { });
        await loop.RunOnceAsync();
        Assert.True(loop.Holding);

        peers.AcceptOnly = 1; // one of the two hubs refuses
        await loop.RunOnceAsync();
        Assert.False(loop.Holding);

        peers.AcceptOnly = null;
        await loop.RunOnceAsync();
        Assert.True(loop.Holding);
        signer.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => loop.RunOnceAsync());
        Assert.False(loop.Holding);
    }

    private sealed class FakePeers : IPeerLeases
    {
        private readonly List<LeaseView> stored = [];

        public bool Accept { get; set; } = true;

        public int? AcceptOnly { get; set; }

        public Task<PeerLeaseSnapshot> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(new PeerLeaseSnapshot(stored.ToList(), new HashSet<string>(Order)));

        public Task<PutTally> PutAsync(SignedRecord lease, CancellationToken ct = default)
        {
            if (!Accept)
            {
                return Task.FromResult(new PutTally(0, Order.Length));
            }

            var l = LeaseRecord.Parser.ParseFrom(lease.Record);
            stored.Clear();
            stored.Add(new LeaseView(l.HolderNode, l.Epoch, l.RenewedAtUnixMs));
            return Task.FromResult(new PutTally(AcceptOnly ?? Order.Length, Order.Length));
        }
    }

    private sealed class FakeSigner(string node) : ILeaseSigner
    {
        private long renewed;

        public List<(string Role, ulong Epoch)> Asked { get; } = [];

        public bool Fail { get; set; }

        public Task<SignedRecord> SignAsync(string role, ulong epoch, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("agent unreachable");
            }

            Asked.Add((role, epoch));
            var l = new LeaseRecord { Role = role, Epoch = epoch, HolderNode = node, RenewedAtUnixMs = ++renewed };
            return Task.FromResult(new SignedRecord { Type = RecordType.Lease, Record = l.ToByteString() });
        }
    }
}
