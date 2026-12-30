using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>Rules the lead's review asked to pin: revocation evaluation, fields, epoch keys, sizes and chunks.</summary>
public sealed class ReviewRuleTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Nk2 = "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ";

    private static (TestRoster T, RosterBook B) Setup()
    {
        var t = new TestRoster("scope-a");
        var b = new RosterBook(t.Verifier());
        Put(b, t.ScopeRecord("node-a"));
        Put(b, t.AdminRecord());
        Put(b, t.AdminRecord(admin: t.Admin2));
        Put(b, t.NodeRecord("node-a", "zan6augvpjvs42mxeb4c", Nk1, "hub"));
        Put(b, t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk2));
        return (t, b);
    }

    private static (VerifyResult V, PutOutcome O) Put(RosterBook b, SignedRecord r)
    {
        var (v, o) = b.Check(r);
        if (v.Ok && o == PutOutcome.Stored)
        {
            b.Set(v.Key, b.Revision + 1, r);
        }

        return (v, o);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MutualAdminRevocationEndsWithBothOutInEitherOrder(bool adminFirst)
    {
        var (t, b) = Setup();
        var one = t.KeyRevocation(t.Admin2, t.Admin);
        var two = t.KeyRevocation(t.Admin, t.Admin2);
        Assert.True(Put(b, adminFirst ? one : two).V.Ok);
        Assert.True(Put(b, adminFirst ? two : one).V.Ok);
        Assert.Null(b.State.ValidAdmin(t.Admin.KeyIdHex));
        Assert.Null(b.State.ValidAdmin(t.Admin2.KeyIdHex));
    }

    [Theory]
    [InlineData("node-a", "", "")]
    [InlineData("", "zan6augvpjvs42mxeb4c", "")]
    public void ARevocationWithFieldsOfAnotherNodeRevokesItsOwnKeyAlone(string node, string mailbox, string nkey)
    {
        var (t, b) = Setup();
        var r = t.Admin.Sign(RecordType.Revocation, new RevocationRecord
        {
            Scope = "scope-a",
            KeyId = ByteString.CopyFrom(t.Identities["node-b"].KeyId),
            NodeId = node,
            Mailbox = mailbox,
            NatsUser = nkey,
        });
        Assert.True(Put(b, r).V.Ok);
        Assert.Null(b.State.ValidNode("node-b"));
        Assert.NotNull(b.State.ValidNode("node-a"));
    }

    // The storage rule (a root-revoked key's records are refused) and evaluation see the same revocations.
    [Fact]
    public void ARootRevocationHoldsAtPutWhateverNodeRecordsCarryTheKey()
    {
        var (t, b) = Setup();
        var key = t.Identities["node-b"];
        Assert.True(Put(b, t.Revocation("node-b", "zan6augvpjvs42mxeb4c", "", t.Root)).V.Ok);
        Assert.True(b.State.IsRevoked(key.KeyIdHex));
        Assert.True(b.State.RootRevoked(key.KeyIdHex));
        Assert.False(Put(b, t.EpochRecord("node-b", "node-b")).V.Ok);
    }

    [Theory]
    [InlineData("*", "", "")]
    [InlineData("", "n6sia6tfe732nvp7jrq*", "")]
    [InlineData("", "", "U>")]
    public void RefusesBadOrWildcardRevocationFields(string node, string mailbox, string nkey)
    {
        var (t, b) = Setup();
        var r = t.Admin.Sign(RecordType.Revocation, new RevocationRecord
        {
            Scope = "scope-a",
            KeyId = ByteString.CopyFrom(t.Identities["node-b"].KeyId),
            NodeId = node,
            Mailbox = mailbox,
            NatsUser = nkey,
        });
        Assert.False(Put(b, r).V.Ok);
    }

    [Fact]
    public void RefusesAnEpochKeyWithAWrongIdOrAPointOffTheCurve()
    {
        var (t, b) = Setup();
        var good = EpochKeyRecord.Parser.ParseFrom(t.EpochRecord("node-b", "node-b").Record);
        var wrongId = new EpochKeyRecord(good) { EpochKeyId = ByteString.CopyFrom(new byte[16]) };
        var bytes = good.PublicKey.ToByteArray();
        bytes[64] ^= 1;
        var offCurve = new EpochKeyRecord(good) { PublicKey = ByteString.CopyFrom(bytes), EpochKeyId = ByteString.CopyFrom(P256.EpochKeyId(bytes)) };
        Assert.False(Put(b, t.Identities["node-b"].Sign(RecordType.EpochKey, wrongId)).V.Ok);
        Assert.False(Put(b, t.Identities["node-b"].Sign(RecordType.EpochKey, offCurve)).V.Ok);
        Assert.True(Put(b, t.Identities["node-b"].Sign(RecordType.EpochKey, good)).V.Ok);
    }

    [Fact]
    public void AnEqualTimeEpochKeyGoesToTheGreaterId()
    {
        var (t, b) = Setup();
        var x = t.EpochRecord("node-b", "node-b", 5);
        var y = t.EpochRecord("node-b", "node-b", 5);
        var xId = EpochKeyRecord.Parser.ParseFrom(x.Record).EpochKeyId;
        var yId = EpochKeyRecord.Parser.ParseFrom(y.Record).EpochKeyId;
        var (low, high) = xId.Span.SequenceCompareTo(yId.Span) < 0 ? (x, y) : (y, x);
        Put(b, high);
        Put(b, low);
        Assert.Equal(RosterState.Hex(EpochKeyRecord.Parser.ParseFrom(high.Record).EpochKeyId), b.State.CurrentEpoch("node-b")!.EpochKeyId.ToString());
    }

    [Fact]
    public void SharedClaimsAreConflictsBothOutAndTheRosterStillRenders()
    {
        var (t, b) = Setup();
        Assert.True(Put(b, t.NodeRecord("node-c", "n6sia6tfe732nvp7jrq5", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG")).V.Ok);
        Assert.False(Put(b, t.NodeRecord("a.>*", "u7rosnvdbooylckkh5sf", "UB3EJLMVOOKOFF6OPATJTHLKS6MGRHRYI62CPYNMXDSWA627GIGBNVOL")).V.Ok);
        Assert.Null(b.State.ValidNode("node-b"));
        Assert.Null(b.State.ValidNode("node-c"));
        var snap = StoredRosterSource.ToSnapshot("scope-a", b.State);
        Thalmesh.Hub.Roster.RosterValidation.Validate(snap);
        Assert.Equal(["node-a"], snap.Nodes.Select(n => n.Id));
    }

    [Fact]
    public void ASameTimeEnrolmentIsStoredAsAConflictAndTakesTheNodeOut()
    {
        var (t, b) = Setup();
        var other = t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk2, "extra");
        var (v, o) = Put(b, other);
        Assert.Equal(PutOutcome.Stored, o);
        Assert.StartsWith("conflict.", v.Key);
        Assert.Null(b.State.ValidNode("node-b"));
        Assert.Equal(PutOutcome.Identical, Put(b, other).O);
    }

    [Fact]
    public void AScopeTieFallsBackToTheHighestVersionWithoutAConflict()
    {
        var (t, b) = Setup();
        Put(b, t.Root.Sign(RecordType.Scope, new ScopeRecord { Scope = "scope-a", RootPublicKey = ByteString.CopyFrom(t.Root.Point), Hubs = { "node-a" }, Version = 2 }));
        Assert.Equal(2UL, b.State.Scope!.Version);
        var (v, _) = Put(b, t.Root.Sign(RecordType.Scope, new ScopeRecord { Scope = "scope-a", RootPublicKey = ByteString.CopyFrom(t.Root.Point), Hubs = { "node-b" }, Version = 2 }));
        Assert.StartsWith("conflict.", v.Key);
        Assert.Equal(1UL, b.State.Scope!.Version);
        Assert.False(Put(b, t.Root.Sign(RecordType.Scope, new ScopeRecord { Scope = "scope-a", RootPublicKey = ByteString.CopyFrom(t.Root.Point), Hubs = { "node-a", "node-a" }, Version = 3 })).V.Ok);
    }

    [Fact]
    public void PrecheckRefusesOversizedAndUnsignedRecordsBeforeTheLock()
    {
        var (t, b) = Setup();
        var known = new HashSet<string> { t.Root.KeyIdHex, t.Admin.KeyIdHex };
        Assert.NotNull(PutPrecheck.Check([], known, out _));
        Assert.NotNull(PutPrecheck.Check(new byte[PutPrecheck.MaxRecordBytes + 1], known, out _));
        Assert.NotNull(PutPrecheck.Check([1, 2, 3], known, out _));
        var unknown = new TestSigner().Sign(RecordType.Admin, new AdminRecord { Scope = "scope-a" });
        Assert.Equal("unknown signer", PutPrecheck.Check(unknown.ToByteArray(), known, out _));
        Assert.Null(PutPrecheck.Check(t.AdminRecord().ToByteArray(), known, out _));
    }

    [Fact]
    public void ChunksStopAt256RecordsOr256KiB()
    {
        var (t, _) = Setup();
        var small = t.AdminRecord();
        var many = Enumerable.Range(1, 300).Select(i => ($"k{i}", (ulong)i, small)).ToList();
        var first = HubApiServer.Chunk(many, 0);
        Assert.Equal(256, first.Records.Count);
        Assert.True(first.More);
        Assert.Equal(256UL, first.Revision);
        Assert.Equal(44, HubApiServer.Chunk(many, first.Revision).Records.Count);

        var big = new SignedRecord(small) { Record = ByteString.CopyFrom(new byte[7000]) };
        var heavy = Enumerable.Range(1, 60).Select(i => ($"h{i}", (ulong)i, big)).ToList();
        var chunk = HubApiServer.Chunk(heavy, 0);
        Assert.True(chunk.More);
        Assert.True(chunk.CalculateSize() <= HubApiServer.ChunkBytes + 1024, $"{chunk.CalculateSize()} bytes");
    }

    [Fact]
    public void AnNkeyThatIsAUserElsewhereOnTheHostIsRefused()
    {
        var t = new TestRoster("scope-a");
        var other = new TestRoster("scope-b");
        var otherBook = new RosterBook(other.Verifier());
        Put(otherBook, other.ScopeRecord("node-x"));
        Put(otherBook, other.AdminRecord());
        Put(otherBook, other.NodeRecord("node-x", "xh2iuycpawt7zbngxgep", Nk2));
        const string serviceKey = "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG";
        var host = new HostUsers([serviceKey]);
        host.Add("scope-b", () => otherBook.State);
        var b = new RosterBook(new RecordVerifier("scope-a", t.Root.Point, host: host));
        Put(b, t.ScopeRecord("node-a"));
        Put(b, t.AdminRecord(Nk1));
        Assert.False(Put(b, t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk2)).V.Ok); // a user in scope-b
        Assert.False(Put(b, t.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", serviceKey)).V.Ok); // a hub service key
        Assert.True(Put(b, t.NodeRecord("node-e", "hjng47qw4okcusziwgvm", "UB3EJLMVOOKOFF6OPATJTHLKS6MGRHRYI62CPYNMXDSWA627GIGBNVOL")).V.Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARootRevocationNextToAnAdminsRevocationOfTheSameKeyStaysCounted(bool rootFirst)
    {
        var (t, b) = Setup();
        var byRoot = t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2, t.Root);
        var byAdmin2 = t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2, t.Admin2);
        Assert.True(Put(b, rootFirst ? byRoot : byAdmin2).V.Ok);
        Assert.True(Put(b, rootFirst ? byAdmin2 : byRoot).V.Ok); // stored per key and signer, none supersedes
        Assert.True(Put(b, t.KeyRevocation(t.Admin2)).V.Ok);
        Assert.Null(b.State.ValidNode("node-b"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReissuedRevocationCountsWhateverArrivesFirst(bool reissueFirst)
    {
        var (t, b) = Setup();
        var original = t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2, t.Admin2);
        var reissued = t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2, t.Admin);
        var adminOut = t.KeyRevocation(t.Admin2);
        foreach (var r in reissueFirst ? new[] { reissued, adminOut, original } : new[] { original, adminOut, reissued })
        {
            var v = Put(b, r).V;
            Assert.True(v.Ok || v.Reason == "signer key is revoked by the root", v.Reason); // 3.3 bounds per signer
        }

        Assert.Null(b.State.ValidNode("node-b"));
        Assert.Null(b.State.ValidAdmin(t.Admin2.KeyIdHex));
    }

    [Fact]
    public void AnAdminRecordOfAnAlreadyRevokedKeyIsStoredSoItsRevocationsCount()
    {
        var (t, b) = Setup();
        var adminRevokesAdmin2 = t.KeyRevocation(t.Admin2, t.Admin);
        var admin2RevokesAdmin = t.KeyRevocation(t.Admin, t.Admin2);
        var fresh = new RosterBook(t.Verifier());
        foreach (var r in new[] { t.ScopeRecord("node-a"), t.AdminRecord(), adminRevokesAdmin2, t.AdminRecord(admin: t.Admin2), admin2RevokesAdmin })
        {
            Assert.True(Put(fresh, r).V.Ok);
        }

        Assert.Null(fresh.State.ValidAdmin(t.Admin.KeyIdHex));
        Assert.Null(fresh.State.ValidAdmin(t.Admin2.KeyIdHex));
    }

    [Fact]
    public void APeerUserIsOnlyForHubsAndNeverTheNodesOwnUser()
    {
        var (t, b) = Setup();
        const string peer = "UC3IK2INE4LMTAGMJKMYXS5KSYKSI2OHUMS2P45SJIFGNDJ6JLAQTXAU";
        SignedRecord With(string id, string mailbox, string nkey, string peerUser, params string[] roles)
        {
            var r = NodeRecord.Parser.ParseFrom(t.NodeRecordBy(t.Admin, id, DeviceKind.Node, mailbox, nkey, 5, roles).Record);
            r.PeerNatsUser = peerUser;
            return t.Admin.Sign(RecordType.Node, r);
        }

        Assert.False(Put(b, With("node-c", "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG", peer)).V.Ok); // not a hub
        Assert.False(Put(b, With("node-a", "zan6augvpjvs42mxeb4c", Nk1, Nk1, "hub")).V.Ok); // its own user
        Assert.False(Put(b, With("node-a", "zan6augvpjvs42mxeb4c", Nk1, "U*", "hub")).V.Ok); // not an nkey
        Assert.True(Put(b, With("node-a", "zan6augvpjvs42mxeb4c", Nk1, peer, "hub")).V.Ok);
        Assert.Equal(peer, StoredRosterSource.ToSnapshot("scope-a", b.State).Nodes.Single(n => n.Id == "node-a").PeerNatsUser);

        // Another node claiming the same peer user as its NATS user is a conflict: both out.
        Assert.True(Put(b, t.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", peer)).V.Ok);
        Assert.Null(b.State.ValidNode("node-a"));
        Assert.Null(b.State.ValidNode("node-c"));
    }
}
