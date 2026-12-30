using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;
using Xunit.Abstractions;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>The reviewer's second-round probes of the roster store, kept as regression tests.</summary>
public sealed class RosterReview2Probes(ITestOutputHelper output)
{
    private const string Mb = "aaaaaaaaaaaaaaaaaaaa";
    private const string Nk = "UAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static int PutAll(RosterBook book, IEnumerable<SignedRecord> records, ref ulong rev)
    {
        var stored = 0;
        foreach (var r in records)
        {
            var (v, o) = book.Check(r);
            if (v.Ok && o == PutOutcome.Stored)
            {
                book.Set(v.Key, ++rev, r);
                stored++;
            }
        }

        return stored;
    }

    // d020ecd: an EpochKeyRecord over 1 KiB is refused.
    [Fact]
    public void Q3_AnEpochRecordOver1KiBIsRefused()
    {
        var t = new TestRoster("s1");
        var book = new RosterBook(t.Verifier());
        ulong rev = 0;
        PutAll(book, [t.ScopeRecord("hub-1"), t.AdminRecord(), t.NodeRecord("node-a", Mb, Nk, "assistant")], ref rev);
        var key = new TestSigner().Point;
        var rec = new EpochKeyRecord
        {
            Scope = "s1",
            NodeId = "node-a",
            EpochKeyId = ByteString.CopyFrom(P256.EpochKeyId(key)),
            PublicKey = ByteString.CopyFrom(key),
            CreatedAtUnixMs = 5,
        }.ToByteArray();
        var pad = new byte[] { 0xFA, 0x06, 0xD0, 0x0F }.Concat(new byte[2000]).ToArray(); // field 111, length 2000
        var big = EpochKeyRecord.Parser.ParseFrom(rec.Concat(pad).ToArray());
        var signed = t.Identities["node-a"].Sign(RecordType.EpochKey, big);
        var refusal = PutPrecheck.Check(signed.ToByteArray(), RosterStore.SignersOf(book.State, t.Verifier().RootKeyId), out _);
        var stored = refusal is null ? PutAll(book, [signed], ref rev) : 0;
        output.WriteLine($"epoch record of {signed.Record.Length} bytes: precheck '{refusal ?? "ok"}', stored {stored}");
        Assert.Equal(0, stored);
    }

    // d020ecd: mail is dropped only when a counting revocation hits the key of the node's latest NodeRecord among
    // those signed by an admin valid in the evaluated roster. A record from a revoked signer never decides this.
    [Fact]
    public void Q4_ARevokedAdminsRecordNeverDecidesAnotherNodesMailDrop()
    {
        var t = new TestRoster("s1");
        var book = new RosterBook(t.Verifier());
        ulong rev = 0;
        PutAll(book, [t.ScopeRecord("hub-1"), t.AdminRecord(), t.AdminRecord(admin: t.Admin2), t.NodeRecord("node-a", Mb, Nk, "assistant")], ref rev);
        // Admin2 revokes Admin (rule 2, not final): node-a leaves for a reason other than its key's revocation.
        PutAll(book, [t.KeyRevocation(t.Admin, t.Admin2)], ref rev);
        Assert.Null(book.State.ValidNode("node-a"));
        Assert.Empty(StoredRosterSource.ToSnapshot("s1", book.State).RevokedMail);
        // The root revokes some lost key K0 (no NodeRecord carries it).
        var k0 = new TestSigner();
        PutAll(book, [t.KeyRevocation(k0)], ref rev);
        // The revoked Admin (still a stored signer, no root revocation) writes node-a with K0 and a later enrolled_at.
        t.Identities["node-a-k0"] = k0;
        var rogue = t.Admin.Sign(RecordType.Node, new NodeRecord(NodeRecord.Parser.ParseFrom(book.Get("node.node-a")!.Record))
        {
            IdentityPublicKey = ByteString.CopyFrom(k0.Point),
            KeyId = ByteString.CopyFrom(k0.KeyId),
            EnrolledAtUnixMs = 1_000_000,
        });
        var n = PutAll(book, [rogue], ref rev);
        var drop = StoredRosterSource.ToSnapshot("s1", book.State).RevokedMail;
        output.WriteLine($"rogue record stored {n}; mail marked for drop: [{string.Join(",", drop.Keys)}]");
        Assert.DoesNotContain(Mb, drop.Keys);
    }
}
