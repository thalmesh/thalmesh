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

    // A root revocation put, and the evaluation after it, stay linear in the stored records when many NodeRecords carry
    // one key: the field check (V4) is one lookup, not a scan of the key's carriers. Compares 4096 carriers of one key
    // with 4096 carriers of 4096 keys, best of several puts each (after one throwaway), so a loaded machine slows both
    // alike.
    [Fact]
    public void Q5_ARootRevocationPutCostsTheSameWithOneSharedKeyAsWithDistinctKeys()
    {
        var distinct = BestPutMs(sharedKey: false);
        var shared = BestPutMs(sharedKey: true);
        output.WriteLine($"one root revocation put: {shared.Put:F2} ms with one shared key, {distinct.Put:F2} ms with distinct keys");
        output.WriteLine($"the evaluation after it: {shared.Evaluation:F2} ms with one shared key, {distinct.Evaluation:F2} ms with distinct keys");
        Assert.True(shared.Put < 4 * distinct.Put + 5, $"put: shared key {shared.Put:F2} ms against distinct keys {distinct.Put:F2} ms");
        Assert.True(
            shared.Evaluation < 4 * distinct.Evaluation + 20,
            $"evaluation: shared key {shared.Evaluation:F2} ms against distinct keys {distinct.Evaluation:F2} ms");
    }

    // 4 admins at their caps: 4096 NodeRecords, and 4096 root revocations of their keys whose node_id matches none.
    private static (double Put, double Evaluation) BestPutMs(bool sharedKey)
    {
        var t = new TestRoster("s1");
        var book = new RosterBook(t.Verifier());
        ulong rev = 0;
        var admins = Enumerable.Range(0, 4).Select(_ => new TestSigner()).ToList();
        PutAll(book, [t.ScopeRecord("hub-1"), t.AdminRecord(), .. admins.Select(a => t.AdminRecord(admin: a))], ref rev);
        var one = new TestSigner();
        var i = 0;
        foreach (var a in admins)
        {
            for (var k = 0; k < 1024; k++, i++)
            {
                var key = sharedKey ? one : new TestSigner();
                t.Identities["n" + i] = key;
                book.Set("node.n" + i, ++rev, t.NodeRecordBy(a, "n" + i, DeviceKind.Node, ("m" + i).PadRight(12, '0'), NkeyOf(i), 1, "assistant"));
                book.Set("revoked.x" + i, ++rev, t.Root.Sign(RecordType.Revocation, new RevocationRecord
                {
                    Scope = "s1",
                    KeyId = ByteString.CopyFrom(key.KeyId),
                    NodeId = "other" + i,
                    Reason = RevocationReason.Compromised,
                    RevokedAtUnixMs = 3,
                }));
            }
        }

        _ = book.State.RootRevoked(one.KeyIdHex);
        _ = book.State.ValidNodes().Count();
        var (put, evaluation) = (double.MaxValue, double.MaxValue);
        for (var run = 0; run < 8; run++)
        {
            var revocation = t.KeyRevocation(new TestSigner());
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (v, o) = book.Check(revocation);
            Assert.True(v.Ok && o == PutOutcome.Stored, v.Reason);
            book.Set(v.Key, ++rev, revocation);
            _ = book.State.RootRevoked(one.KeyIdHex); // the hub's field checks of every root revocation run here
            var putMs = sw.Elapsed.TotalMilliseconds;
            _ = book.State.ValidNodes().Count(); // the library's evaluation, with its own field checks
            if (run > 0) // the first run warms up
            {
                put = Math.Min(put, putMs);
                evaluation = Math.Min(evaluation, sw.Elapsed.TotalMilliseconds - putMs);
            }
        }

        return (put, evaluation);
    }

    private static string NkeyOf(int i) =>
        Nk.Substring(0, 50) + string.Concat(i.ToString("D6").Select(c => (char)('A' + (c - '0'))));
}
