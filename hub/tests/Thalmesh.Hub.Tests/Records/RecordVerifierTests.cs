using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The roster rules: what the hub refuses at put (checks on the record alone, a known signer) and what it decides at
/// evaluation from everything stored (contract 3.3).
/// </summary>
public sealed class RecordVerifierTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Nk2 = "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ";

    private static (TestRoster T, RosterState S, RecordVerifier V) Setup()
    {
        var t = new TestRoster("scope-a");
        var s = t.Verifier().NewState();
        s.Add(t.ScopeRecord("node-a"));
        s.Add(t.AdminRecord());
        s.Add(t.NodeRecord("node-a", "zan6augvpjvs42mxeb4c", Nk1, "hub"));
        s.Add(t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk2));
        return (t, s, t.Verifier());
    }

    [Fact]
    public void AcceptsCorrectlySignedRecordsUnderTheirKeys()
    {
        var (t, s, v) = Setup();
        Assert.Equal("scope.1", v.Verify(t.ScopeRecord("node-a"), s).Key);
        Assert.Equal("admin." + t.Admin.KeyIdHex, v.Verify(t.AdminRecord(), s).Key);
        Assert.Equal("node.node-a", v.Verify(t.NodeRecord("node-a", "zan6augvpjvs42mxeb4c", Nk1), s).Key);
        Assert.Equal("epoch.node-b." + t.Identities["node-b"].KeyIdHex, v.Verify(t.EpochRecord("node-b", "node-b"), s).Key);
        var rev = t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(rev.Record.Span).AsSpan(0, 16));
        Assert.Equal($"revoked.{t.Identities["node-b"].KeyIdHex}.{t.Admin.KeyIdHex}.{hash}", v.Verify(rev, s).Key);
    }

    [Fact]
    public void AnotherNodesEpochKeyIsRefusedAndNeverCurrent()
    {
        var (t, s, v) = Setup();
        var forged = t.EpochRecord("node-b", "node-a");
        Assert.False(v.Verify(forged, s).Ok); // only node-b's own identity key signs node-b's epochs (3.3)
        s.Add(forged);
        Assert.Null(s.CurrentEpoch("node-b"));
    }

    [Fact]
    public void RefusesRecordsUnderTheWrongSigner()
    {
        var (t, s, v) = Setup();
        var adminSignedAdmin = t.Admin.Sign(RecordType.Admin, AdminRecord.Parser.ParseFrom(t.AdminRecord().Record));
        Assert.False(v.Verify(adminSignedAdmin, s).Ok);
        var nodeSignedNode = t.Identities["node-a"].Sign(RecordType.Node, NodeRecord.Parser.ParseFrom(t.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", Nk2).Record));
        Assert.False(v.Verify(nodeSignedNode, s).Ok);
        var otherRoot = new TestRoster("scope-a");
        Assert.False(v.Verify(otherRoot.ScopeRecord("node-a"), s).Ok);
    }

    [Fact]
    public void RefusesATamperedRecordAndAnotherScope()
    {
        var (t, s, v) = Setup();
        var good = t.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", Nk2);
        var bytes = good.Record.ToByteArray();
        bytes[^1] ^= 1;
        Assert.False(v.Verify(new SignedRecord(good) { Record = ByteString.CopyFrom(bytes) }, s).Ok);
        var other = new TestRoster("scope-b");
        Assert.False(v.Verify(other.ScopeRecord("node-a"), s).Ok);
    }

    [Fact]
    public void RevocationIsPermanentAndRevokingTheAdminVoidsItsNodes()
    {
        var (t, s, v) = Setup();
        s.Add(t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2));
        Assert.Null(s.ValidNode("node-b"));
        s.Add(t.EpochRecord("node-b", "node-b"));
        Assert.Null(s.CurrentEpoch("node-b"));
        Assert.NotNull(s.ValidNode("node-a"));
        s.Add(t.Root.Sign(RecordType.Revocation, new RevocationRecord { Scope = "scope-a", KeyId = ByteString.CopyFrom(t.Admin.KeyId) }));
        Assert.Null(s.ValidNode("node-a"));
        var byRevokedAdmin = t.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG");
        Assert.True(v.Verify(byRevokedAdmin, s).Ok); // stored; N1 decides
        s.Add(byRevokedAdmin);
        Assert.Null(s.ValidNode("node-c"));
    }

    [Fact]
    public void RefusesARootSignedNodeRecordAndRevokingTheRoot()
    {
        var (t, s, v) = Setup();
        var rootNode = t.NodeRecordBy(t.Root, "node-c", DeviceKind.Node, "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG", 1);
        Assert.False(v.Verify(rootNode, s).Ok);
        Assert.False(v.Verify(t.KeyRevocation(t.Root), s).Ok);
    }

    [Fact]
    public void ARevocationThatNamesAnotherNodesMailboxDropsOnlyTheMailOfItsOwnKey()
    {
        var (t, s, v) = Setup();
        var other = s.ValidNode("node-a")!;
        var own = s.ValidNode("node-b")!.Mailbox;
        var revocation = t.Revocation("node-b", other.Mailbox, other.NatsUser);
        Assert.True(v.Verify(revocation, s).Ok);
        s.Add(revocation);
        var snapshot = StoredRosterSource.ToSnapshot("scope-a", s);
        Assert.Null(s.ValidNode("node-b"));
        Assert.Equal(["node-a"], snapshot.Nodes.Select(n => n.Id));
        Assert.Equal([own], snapshot.RevokedMail.Keys);
    }

    [Fact]
    public void AFutureEpochKeyIsNotCurrentAndAMailboxClaimTakesOutBoth()
    {
        var (t, s, v) = Setup();
        var future = t.EpochRecord("node-b", "node-b", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds());
        Assert.False(v.Verify(future, s).Ok); // refused at put (3.3); a later re-offer may pass
        s.Add(future);
        Assert.Null(s.CurrentEpoch("node-b")); // and never current (E3)
        var reused = t.NodeRecord("node-c", "n6sia6tfe732nvp7jrq5", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG");
        Assert.True(v.Verify(reused, s).Ok); // a shared claim is a conflict, stored and evaluated like Load
        s.Add(reused);
        Assert.Null(s.ValidNode("node-c"));
        Assert.Null(s.ValidNode("node-b"));
    }

    [Fact]
    public void ARevocationBySinceRevokedAdminDoesNotCount()
    {
        var (t, s, v) = Setup();
        s.Add(t.AdminRecord(admin: t.Admin2));
        s.Add(t.Revocation("node-a", "zan6augvpjvs42mxeb4c", Nk1, t.Admin2));
        Assert.Null(s.ValidNode("node-a"));
        s.Add(t.KeyRevocation(t.Admin2));
        Assert.NotNull(s.ValidNode("node-a"));
    }

    [Fact]
    public void AnAdminRevokedByAnotherAdminNoLongerRevokes()
    {
        var (t, s, _) = Setup();
        s.Add(t.AdminRecord(admin: t.Admin2));
        s.Add(t.Revocation("node-a", "zan6augvpjvs42mxeb4c", Nk1, t.Admin2)); // admin 2 revokes node-a
        Assert.Null(s.ValidNode("node-a"));
        s.Add(t.KeyRevocation(t.Admin2, t.Admin)); // admin 1 revokes admin 2
        Assert.NotNull(s.ValidNode("node-a"));
        Assert.Null(s.ValidAdmin(t.Admin2.KeyIdHex));
    }

    [Fact]
    public void AdminsRevokingEachOtherEndBothRevoked()
    {
        var (t, s, _) = Setup();
        s.Add(t.AdminRecord(admin: t.Admin2));
        s.Add(t.KeyRevocation(t.Admin2, t.Admin));
        s.Add(t.KeyRevocation(t.Admin, t.Admin2));
        Assert.Null(s.ValidAdmin(t.Admin.KeyIdHex));
        Assert.Null(s.ValidAdmin(t.Admin2.KeyIdHex));
    }

    [Fact]
    public void OnlyAMailboxOfTheRevokedKeysRecordIsMarkedForPurging()
    {
        var (t, s, _) = Setup();
        var junk = new TestSigner();
        s.Add(t.Admin.Sign(RecordType.Revocation, new RevocationRecord
        {
            Scope = "scope-a",
            KeyId = ByteString.CopyFrom(junk.KeyId),
            NodeId = "node-b",
            Mailbox = "n6sia6tfe732nvp7jrq5",
        }));
        Assert.Empty(StoredRosterSource.ToSnapshot("scope-a", s).RevokedMail.Keys);
        s.Add(t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2));
        Assert.Equal(["n6sia6tfe732nvp7jrq5"], StoredRosterSource.ToSnapshot("scope-a", s).RevokedMail.Keys);
    }
}
