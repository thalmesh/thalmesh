using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Service;
using Thalmesh.Messaging.V1;
using static Thalmesh.Hub.Tests.Records.RosterCopierTests;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The roster copy's third review round: no fail-back over a holder that did not answer this look, the refusal
/// memory's signer snapshot, and refusal reasons that tell an unknown signer from a bad signature.
/// </summary>
public sealed class RosterCopierRound3Tests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Nk2 = "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ";
    private const string Mb1 = "zan6augvpjvs42mxeb4c";
    private const string Mb2 = "n6sia6tfe732nvp7jrq5";
    private static readonly string[] Order = ["hub-self", "hub-b"];

    [Fact]
    public async Task OneTimedOutLeaseGetFromALiveHolderDoesNotLetThisHubFailBack()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "GATE_TIMEOUT");
        await using var peers = new FakePeers();
        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord()]);
        var copier = Copier(f, peers, store);
        var gate = PeerWiring.CaughtUpGate(copier);
        var decider = new HubLeaseDecider("hub-self", new FakeTimeProvider(DateTimeOffset.UtcNow), TimeSpan.FromMinutes(10));
        var lease = new[] { new LeaseView("hub-b", 5, 1) }; // fresh, reported by this hub's own store

        // B's lease.get timed out this look: only this hub answered, so the gate is trivially true. No fail-back.
        var silent = new PeerLeaseSnapshot(lease, new HashSet<string> { "hub-self" });
        Assert.Equal(LeaseAction.StandBy, decider.Decide(silent.Views, Order, silent.Reachable, gate(silent), failBackReady: true).Action);

        // B answers and its roster is copied in full: now the fail-back may go.
        await copier.RefreshAsync();
        var answered = new PeerLeaseSnapshot(lease, new HashSet<string> { "hub-self", "hub-b" });
        var d = decider.Decide(answered.Views, Order, answered.Reachable, gate(answered), failBackReady: true);
        Assert.Equal((LeaseAction.TakeOver, true), (d.Action, d.FailBack));
    }

    [Fact]
    public async Task ARefusalAfterTheSignersChangedInTheSameRoundStillReopensTheFirstOne()
    {
        await using var f = await ApiFixture.StartAsync();
        var (t, store) = await FreshStoreAsync(f, "COPY_SNAPSHOT");
        await using var peers = new FakePeers { ChunkSize = 1 }; // one record per chunk: the order below holds
        var admin3 = new TestSigner();
        var byAdmin2 = t.NodeRecordBy(t.Admin2, "node-a", DeviceKind.Node, Mb1, Nk1, 1); // refused: admin2 not known yet
        var byAdmin3 = t.NodeRecordBy(admin3, "node-b", DeviceKind.Node, Mb2, Nk2, 1); // refused: admin3 never known
        // The admin2 record arrives after byAdmin2 in the same refresh (it changes the signers), then byAdmin3 is refused.
        peers.Serves("hub-b", [t.ScopeRecord("hub-self"), t.AdminRecord(), byAdmin2, t.AdminRecord(admin: t.Admin2), byAdmin3]);
        var copier = Copier(f, peers, store);
        await copier.RefreshAsync(); // round 0: byAdmin2 refused, admin2 stored, byAdmin3 refused
        Assert.Null((await store.StateAsync()).ValidNode("node-a"));
        await copier.RefreshAsync(); // round 1 (not a full round): the signers differ from when the memory started
        Assert.NotNull((await store.StateAsync()).ValidNode("node-a"));
    }

    [Fact]
    public void AnUnknownSignerAndABadSignatureAreDistinctRefusals()
    {
        var t = new TestRoster("scope-a");
        var b = new RosterBook(t.Verifier());
        foreach (var r in new[] { t.ScopeRecord("hub-1"), t.AdminRecord() })
        {
            var (v, o) = b.Check(r);
            b.Set(v.Key, b.Revision + 1, r);
        }

        var unknown = t.NodeRecordBy(t.Admin2, "node-a", DeviceKind.Node, Mb1, Nk1, 1);
        Assert.Equal(Refusals.UnknownSigner, b.Check(unknown).Verdict.Reason);
        var bad = t.NodeRecord("node-a", Mb1, Nk1);
        var sig = bad.Signature.Value.ToByteArray();
        sig[^1] ^= 1;
        bad.Signature = new Signature(bad.Signature) { Value = ByteString.CopyFrom(sig) };
        Assert.Equal(Refusals.BadSignature, b.Check(bad).Verdict.Reason);
    }
}
