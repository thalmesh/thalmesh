using System.Numerics;
using Google.Protobuf;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Records;
using Thalmesh.Messaging.V1;
using Xunit.Abstractions;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The reviewer's probes of the roster store, kept as regression tests: each failed while its finding was open.
/// </summary>

public sealed class RosterReviewProbes(ITestOutputHelper output)
{
    private const string Mb = "aaaaaaaaaaaaaaaaaaaa";
    private const string Mb2 = "bbbbbbbbbbbbbbbbbbbb";
    private const string Nk = "UAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Nk2 = "UBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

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

    private static (TestRoster T, RosterBook Book, ulong Rev) Seed()
    {
        var t = new TestRoster("s1");
        var book = new RosterBook(t.Verifier());
        ulong rev = 0;
        PutAll(book, [t.ScopeRecord("hub-1"), t.AdminRecord(), t.NodeRecord("node-a", Mb, Nk, "assistant")], ref rev);
        return (t, book, rev);
    }

    [Fact]
    public void P1_UnknownFieldsInTheEnvelopeStoreUnboundedCopies()
    {
        var (t, book, rev) = Seed();
        var real = book.Get("node.node-a")!;
        var variants = Enumerable.Range(1, 100).Select(i =>
        {
            var bytes = real.ToByteArray().Concat(new byte[] { 0xF8, 0x06, (byte)i }).ToArray(); // field 111 varint i
            return SignedRecord.Parser.ParseFrom(bytes);
        });
        var stored = PutAll(book, variants, ref rev);
        output.WriteLine($"stored {stored} copies of one NodeRecord; entries {book.Entries.Count}; valid node-a: {book.State.ValidNode("node-a") is not null}");
        Assert.Equal(0, stored);
    }

    [Fact]
    public void P2_HighSTwinIsStoredAsASecondCopy()
    {
        var (t, book, rev) = Seed();
        var real = book.Get("node.node-a")!;
        var twin = HighS(real);
        var stored = PutAll(book, [twin], ref rev);
        output.WriteLine($"high-S twin stored: {stored}");
        Assert.Equal(0, stored);
    }

    [Fact]
    public void P3_ARevokedAdminAndARevokedNodeKeepFillingTheStore()
    {
        var (t, book, rev) = Seed();
        PutAll(book, [t.AdminRecord(admin: t.Admin2), t.KeyRevocation(t.Admin2)], ref rev);
        Assert.Null(book.State.ValidAdmin(t.Admin2.KeyIdHex));
        var revs = Enumerable.Range(0, 100).Select(_ => t.KeyRevocation(new TestSigner(), t.Admin2));
        var a = PutAll(book, revs, ref rev);
        PutAll(book, [t.Revocation("node-a", Mb, Nk)], ref rev);
        Assert.Null(book.State.ValidNode("node-a"));
        var epochs = Enumerable.Range(0, 100).Select(i => t.EpochRecord("victim-" + i, "node-a", 5));
        var b = PutAll(book, epochs, ref rev);
        output.WriteLine($"revoked admin stored {a} revocations; revoked node stored {b} epoch records for other node ids; entries {book.Entries.Count}");
        Assert.Equal(0, a + b);
    }

    [Fact]
    public void P4_AReEnrolledNodesNewKeyIsNotAKnownSigner()
    {
        var (t, book, rev) = Seed();
        PutAll(book, [t.Revocation("node-a", Mb, Nk)], ref rev);
        t.Identities["node-a"] = new TestSigner();
        var re = t.NodeRecordBy(t.Admin, "node-a", DeviceKind.Node, Mb2, Nk2, 2, "assistant");
        PutAll(book, [re], ref rev);
        var s = book.State;
        Assert.NotNull(s.ValidNode("node-a"));
        var known = RosterStore.SignersOf(s, t.Verifier().RootKeyId);
        var epoch = t.EpochRecord("node-a", "node-a", 5);
        var refusal = PutPrecheck.Check(epoch.ToByteArray(), known, out _);
        output.WriteLine($"valid node-a key {RosterState.Hex(s.ValidNode("node-a")!.KeyId)}; node.node-a holds {RosterState.Hex(s.Nodes["node-a"].Record.KeyId)}; precheck: {refusal ?? "ok"}");
        Assert.Null(refusal);
    }

    [Fact]
    public void P5_AdminNatsUserDependsOnArrivalOrder()
    {
        var t = new TestRoster("s1");
        var a1 = t.AdminRecord(Thalmesh.Hub.Tests.Nats.TestKey.Create().Public);
        var a2 = t.AdminRecord(Thalmesh.Hub.Tests.Nats.TestKey.Create().Public);
        string Render(params SignedRecord[] order)
        {
            var book = new RosterBook(t.Verifier());
            ulong rev = 0;
            PutAll(book, [t.ScopeRecord("hub-1"), .. order], ref rev);
            return string.Join(",", StoredRosterSource.ToSnapshot("s1", book.State).Admins.Select(a => a.NatsUser));
        }

        var x = Render(a1, a2);
        var y = Render(a2, a1);
        output.WriteLine($"order1 renders {x}; order2 renders {y}");
        Assert.Equal(x, y);
    }

    [Fact]
    public void P6_EpochCreatedAtZeroIsCurrentAndRootMayBeAdmin()
    {
        var (t, book, rev) = Seed();
        PutAll(book, [t.EpochRecord("node-a", "node-a", 0)], ref rev);
        var e = book.State.CurrentEpoch("node-a");
        var rootAdmin = t.AdminRecord(admin: t.Root);
        var (v, _) = book.Check(rootAdmin);
        output.WriteLine($"created_at=0 current: {e is not null} (Go E3 rejects); root AdminRecord accepted: {v.Ok} (Go A2 rejects)");
        Assert.Null(e);
        Assert.False(v.Ok);
    }

    private static SignedRecord HighS(SignedRecord real)
    {
        var n = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);
        var sig = real.Signature.Value.ToByteArray();
        var s = new BigInteger(sig.AsSpan(32), isUnsigned: true, isBigEndian: true);
        var s2 = (n - s).ToByteArray(isUnsigned: true, isBigEndian: true);
        var twin = real.Clone();
        twin.Signature.Value = ByteString.CopyFrom(sig[..32].Concat(new byte[32 - s2.Length]).Concat(s2).ToArray());
        return twin;
    }

    [Fact]
    public void P8_AnyoneKnocksOutANodeAndTheScopeWithATwinOfItsOwnRecord()
    {
        var (t, book, rev) = Seed();
        Assert.NotNull(book.State.ValidNode("node-a"));
        Assert.NotNull(book.State.Scope);
        var unknown = SignedRecord.Parser.ParseFrom(book.Get("scope.1")!.ToByteArray().Concat(new byte[] { 0xF8, 0x06, 1 }).ToArray());
        PutAll(book, [HighS(book.Get("node.node-a")!), unknown], ref rev);
        output.WriteLine($"after one twin each: node-a valid {book.State.ValidNode("node-a") is not null}, scope {(book.State.Scope is null ? "none" : "v" + book.State.Scope.Version)}");
        Assert.NotNull(book.State.ValidNode("node-a"));
        Assert.NotNull(book.State.Scope);
    }

    [Fact]
    public async Task P9_AnAppKnocksOutAnotherNodeOverTheRealApi()
    {
        await using var f = await ApiFixture.StartAsync();
        Assert.NotNull(f.Roster.Published.ValidNode("node-v"));
        var entries = await f.Roster.EntriesAsync();
        var real = entries.Single(e => e.Key == "node.node-v").Record;
        var put = await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Thalmesh.Hub.Tests.Nats.LoopbackScope.Scope), HighS(real));
        var scopeRec = entries.Single(e => e.Key.StartsWith("scope.")).Record;
        var put2 = await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Thalmesh.Hub.Tests.Nats.LoopbackScope.Scope), HighS(scopeRec));
        output.WriteLine($"scope twin ok={put2.Ok}; scope now {(f.Roster.Published.Scope is null ? "none" : "v" + f.Roster.Published.Scope.Version)}; hubs in snapshot [{string.Join(",", StoredRosterSource.ToSnapshot(Thalmesh.Hub.Tests.Nats.LoopbackScope.Scope, f.Roster.Published).Hubs)}]");
        var snap = StoredRosterSource.ToSnapshot(Thalmesh.Hub.Tests.Nats.LoopbackScope.Scope, f.Roster.Published);
        output.WriteLine($"app put ok={put.Ok} reason='{put.Reason}'; node-v valid now {f.Roster.Published.ValidNode("node-v") is not null}; rendered nodes [{string.Join(",", snap.Nodes.Select(n => n.Id))}]");
        Assert.NotNull(f.Roster.Published.ValidNode("node-v"));
    }

    [Fact]
    public void P11_EvaluationCostUnderARevocationFlood()
    {
        var (t, book, rev) = Seed();
        PutAll(book, [t.AdminRecord(admin: t.Admin2), t.KeyRevocation(t.Admin2)], ref rev);
        foreach (var n in new[] { 1000, 2000, 4000 })
        {
            var b = new RosterBook(t.Verifier());
            ulong r = 0;
            PutAll(b, book.Entries.Select(e => e.Record), ref r);
            foreach (var x in Enumerable.Range(0, n).Select(_ => t.KeyRevocation(new TestSigner(), t.Admin2)))
            {
                b.Set("revoked.x" + r, ++r, x);
            }

            _ = b.State.ValidNodes().Count(); // the stored flood, evaluated once

            var sw = System.Diagnostics.Stopwatch.StartNew();
            b.Set("probe", ++r, t.KeyRevocation(new TestSigner(), t.Admin2));
            _ = b.State.ValidNodes().Count();
            output.WriteLine($"{n} flood revocations: one put's state update {sw.ElapsedMilliseconds} ms");
            Assert.True(sw.ElapsedMilliseconds < 250, $"{n} flood revocations: one put took {sw.ElapsedMilliseconds} ms");
        }
    }
}
