using Google.Protobuf;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>How leases in a peer hub's reply are seen: valid, void with their epoch, or ignored.</summary>
public sealed class PeerLeaseViewTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Nk2 = "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ";

    [Fact]
    public void AValidLeaseIsSeenAsIs()
    {
        var (t, b) = Setup();
        var v = PeerLeaseView.From(t.Lease("hub", "hub-2", 4).ToByteArray(), b.State, "scope-a", t.Verifier());
        Assert.Equal(new LeaseView("hub-2", 4, 4), v);
    }

    [Fact]
    public void ALeaseOfARevokedHolderIsVoidAndKeepsItsEpoch()
    {
        var (t, b) = Setup();
        var lease = t.Lease("hub", "hub-2", 9);
        Put(b, t.Revocation("hub-2", "n6sia6tfe732nvp7jrq5", Nk2));
        var v = PeerLeaseView.From(lease.ToByteArray(), b.State, "scope-a", t.Verifier());
        Assert.Equal(new LeaseView("hub-2", 9, 4, HolderValid: false), v);
    }

    [Fact]
    public void ForgedMismatchedAndGarbageLeasesAreIgnored()
    {
        var (t, b) = Setup();
        var forger = new TestSigner();
        var asHub2 = new LeaseRecord { Scope = "scope-a", Role = "hub", HolderNode = "hub-2", Epoch = 1_000_000, RenewedAtUnixMs = 1 };
        var forged = forger.Sign(RecordType.Lease, asHub2);
        var otherScope = t.Identities["hub-2"].Sign(RecordType.Lease, new LeaseRecord(asHub2) { Scope = "scope-b" });
        var otherRole = t.Identities["hub-2"].Sign(RecordType.Lease, new LeaseRecord(asHub2) { Role = "assistant" });
        var byOtherHub = t.Identities["hub-1"].Sign(RecordType.Lease, asHub2);
        var unsigned = new SignedRecord { Type = RecordType.Lease, Record = asHub2.ToByteString() };
        foreach (var r in new[] { forged, otherScope, otherRole, byOtherHub, unsigned })
        {
            Assert.Null(PeerLeaseView.From(r.ToByteArray(), b.State, "scope-a", t.Verifier()));
        }

        Assert.Null(PeerLeaseView.From([0xff, 0x01, 0x02], b.State, "scope-a", t.Verifier()));
    }

    private static (TestRoster T, RosterBook B) Setup()
    {
        var t = new TestRoster("scope-a");
        var b = new RosterBook(t.Verifier());
        Put(b, t.ScopeRecord("hub-1", "hub-2"));
        Put(b, t.AdminRecord());
        Put(b, t.NodeRecord("hub-1", "zan6augvpjvs42mxeb4c", Nk1, "hub"));
        Put(b, t.NodeRecord("hub-2", "n6sia6tfe732nvp7jrq5", Nk2, "hub"));
        return (t, b);
    }

    private static void Put(RosterBook b, SignedRecord r)
    {
        var (v, o) = b.Check(r);
        Assert.True(v.Ok, v.Reason);
        if (o == PutOutcome.Stored)
        {
            b.Set(v.Key, b.Revision + 1, r);
        }
    }
}
