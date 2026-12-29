using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The storage bounds of contract 3.3: no copies through unknown envelope fields, conflict keys over the signed parts
/// only, epoch records only from their own node's key and one per node and key, the newest kept in any order.
/// </summary>
public sealed class StorageBoundTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";
    private const string Nk2 = "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ";

    [Fact]
    public void AnEnvelopeWithUnknownFieldsIsRefusedAndTheConflictKeyIgnoresTheEnvelope()
    {
        var (t, b) = Setup();
        var record = t.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG");
        var padded = SignedRecord.Parser.ParseFrom([.. record.ToByteArray(), 0x78, 0x01]); // field 15 = 1
        Assert.True(SignedEnvelope.HasUnknownFields(padded));
        Assert.Equal(PutOutcome.Refused, b.Check(padded).Outcome);
        Assert.NotNull(PutPrecheck.Check(padded.ToByteArray(), new HashSet<string> { t.Admin.KeyIdHex }, out _));
        Assert.Equal(RosterBook.ConflictKey(record), RosterBook.ConflictKey(padded));

        var sigPadded = record.Clone();
        sigPadded.Signature = Signature.Parser.ParseFrom([.. record.Signature.ToByteArray(), 0x78, 0x01]);
        Assert.Equal(PutOutcome.Refused, b.Check(sigPadded).Outcome);
    }

    [Fact]
    public void EpochRecordsKeepOnlyTheNewestPerNodeAndKeyInAnyOrder()
    {
        var (t, _) = Setup();
        var epochs = new[] { 5L, 9L, 7L }.Select(c => t.EpochRecord("node-b", "node-b", c)).ToList();
        foreach (var order in new[] { new[] { 0, 1, 2 }, new[] { 2, 1, 0 }, new[] { 1, 0, 2 } })
        {
            var (_, b) = Setup(t);
            var outcomes = order.Select(i => Put(b, epochs[i])).ToList();
            var stored = b.Entries.Where(e => e.Record.Type == RecordType.EpochKey).ToList();
            Assert.Single(stored);
            Assert.Equal(9, EpochKeyRecord.Parser.ParseFrom(stored[0].Record.Record).CreatedAtUnixMs);
            Assert.Equal(9, b.State.CurrentEpoch("node-b")!.CreatedAtUnixMs);
            Assert.Contains(PutOutcome.Superseded, outcomes.Skip(1).Concat([Put(b, epochs[0])]));
        }
    }

    [Fact]
    public void NothingSignedByARootRevokedKeyIsStored()
    {
        var (t, b) = Setup();
        Put(b, t.AdminRecord(admin: t.Admin2));
        Assert.Equal(PutOutcome.Stored, Put(b, t.KeyRevocation(t.Admin2)));
        var (v, o) = b.Check(t.NodeRecordBy(t.Admin2, "node-c", Messaging.V1.DeviceKind.Node, "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG", 5));
        Assert.Equal((PutOutcome.Refused, "signer key is revoked by the root"), (o, v.Reason));

        // A node identity key the root revoked signs nothing more either, not even its own epoch.
        Assert.Equal(PutOutcome.Stored, Put(b, t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2, t.Root)));
        Assert.Equal(PutOutcome.Refused, b.Check(t.EpochRecord("node-b", "node-b", 11)).Outcome);

        // Rule-2 revocations by an admin are not final: that signer still stores.
        var (t2, b2) = Setup();
        Put(b2, t2.AdminRecord(admin: t2.Admin2));
        Put(b2, t2.KeyRevocation(t2.Admin2, t2.Admin));
        Assert.Equal(PutOutcome.Stored, b2.Check(t2.NodeRecordBy(t2.Admin2, "node-c", Messaging.V1.DeviceKind.Node, "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG", 5)).Outcome);
    }

    [Fact]
    public void AnAdminKeyStoresAtMostTheCapOfNodeRecordsAndTheRootIsUncapped()
    {
        var (t, b) = Setup();
        const string nk = "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG";
        var already = b.State.AllNodeRecords.Count(); // node-a and node-b, both by Admin
        SignedRecord last = null!;
        for (var i = already; i < SignerBounds.Cap; i++)
        {
            last = t.NodeRecordBy(t.Admin, $"n-{i}", Messaging.V1.DeviceKind.Node, Mailbox(i), nk, 5);
            b.Set($"node.n-{i}", b.Revision + 1, last); // stored as a put would; checked once below
        }

        var over = t.NodeRecordBy(t.Admin, "n-over", Messaging.V1.DeviceKind.Node, Mailbox(99999), nk, 5);
        var (v, o) = b.Check(over);
        Assert.Equal((PutOutcome.Refused, SignerBounds.CapReason), (o, v.Reason));
        Assert.Equal(PutOutcome.Identical, b.Check(last).Outcome); // a re-offer of a stored record is still fine
        Assert.Equal(PutOutcome.Stored, Put(b, t.Revocation("node-b", "n6sia6tfe732nvp7jrq5", Nk2))); // revocations have their own cap
        Assert.Equal(PutOutcome.Stored, Put(b, t.Revocation("node-a", "zan6augvpjvs42mxeb4c", Nk1, t.Root))); // root uncapped
    }

    private static string Mailbox(int i)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var chars = new char[20];
        for (var k = 0; k < 20; k++)
        {
            chars[k] = alphabet[(i >> (5 * (k % 4))) & 31 ^ k];
        }

        return new string(chars);
    }

    [Fact]
    public void ANodeWhoseMailboxIsAnAdminKeyIdIsNotRendered()
    {
        var (t, b) = Setup();
        Put(b, t.NodeRecord("node-c", t.Admin.KeyIdHex, "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG"));
        var snap = StoredRosterSource.ToSnapshot("scope-a", b.State);
        Assert.DoesNotContain(snap.Nodes, n => n.Id == "node-c");
        Assert.Contains(snap.Nodes, n => n.Id == "node-b");
    }

    [Fact]
    public void MailIsDroppedByTheIdentityKeyOfTheLatestNodeRecord()
    {
        var (t, b) = Setup();
        var oldKey = t.Identities["node-b"];
        t.Identities["node-b"] = new TestSigner(); // re-enrolled with a new key and the same mailbox
        Put(b, t.NodeRecordBy(t.Admin, "node-b", Messaging.V1.DeviceKind.Node, "n6sia6tfe732nvp7jrq5", Nk2, 9));
        var revokeOld = t.Admin.Sign(RecordType.Revocation, new RevocationRecord { Scope = "scope-a", KeyId = ByteString.CopyFrom(oldKey.KeyId) });
        Put(b, revokeOld);
        Assert.Empty(StoredRosterSource.ToSnapshot("scope-a", b.State).RevokedMail); // the latest key is not revoked

        var revokeNew = t.Admin.Sign(RecordType.Revocation, new RevocationRecord { Scope = "scope-a", KeyId = ByteString.CopyFrom(t.Identities["node-b"].KeyId) });
        Put(b, revokeNew); // no node_id or mailbox in the revocation: the key decides
        var drop = StoredRosterSource.ToSnapshot("scope-a", b.State).RevokedMail;
        Assert.Equal($"node-b.{t.Identities["node-b"].KeyIdHex}", drop["n6sia6tfe732nvp7jrq5"]);
    }

    [Fact]
    public void APeerHubsNodeIdSharesTheInboxNamespaceWithMailboxesAndAdminKeyIds()
    {
        const string peer = "UC3IK2INE4LMTAGMJKMYXS5KSYKSI2OHUMS2P45SJIFGNDJ6JLAQTXAU";
        var (t, b) = Setup();
        SignedRecord Hub(string id, string mailbox, string nkey)
        {
            var r = NodeRecord.Parser.ParseFrom(t.NodeRecordBy(t.Admin, id, Messaging.V1.DeviceKind.Node, mailbox, nkey, 5, "hub").Record);
            r.PeerNatsUser = peer;
            return t.Admin.Sign(RecordType.Node, r);
        }

        // A hub named like another node's mailbox: both out.
        Put(b, Hub("n6sia6tfe732nvp7jrq5", "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG"));
        Assert.Null(b.State.ValidNode("n6sia6tfe732nvp7jrq5"));
        Assert.Null(b.State.ValidNode("node-b"));

        // A hub named like an admin key id: out, the admin stays.
        var (t2, b2) = Setup();
        var id = t2.Admin.KeyIdHex;
        var r2 = NodeRecord.Parser.ParseFrom(t2.NodeRecordBy(t2.Admin, id, Messaging.V1.DeviceKind.Node, "u7rosnvdbooylckkh5sf", "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG", 5, "hub").Record);
        r2.PeerNatsUser = peer;
        Put(b2, t2.Admin.Sign(RecordType.Node, r2));
        Assert.Null(b2.State.ValidNode(id));
        Assert.NotNull(b2.State.ValidAdmin(id));
    }

    [Fact]
    public void AnEpochRecordOverOneKibIsRefused()
    {
        var (t, b) = Setup();
        var plain = t.EpochRecord("node-b", "node-b", 5);
        var known = new HashSet<string> { t.Identities["node-b"].KeyIdHex };
        Assert.Null(PutPrecheck.Check(plain.ToByteArray(), known, out _));
        var record = EpochKeyRecord.Parser.ParseFrom(plain.Record).ToByteArray();
        var junk = new byte[] { 0x82, 0x06, 0xa0, 0x07 }.Concat(new byte[928]); // unknown field 96, 928 bytes
        var big = t.Identities["node-b"].Sign(RecordType.EpochKey, EpochKeyRecord.Parser.ParseFrom([.. record, .. junk]));
        Assert.True(big.ToByteArray().Length > PutPrecheck.MaxSmallRecordBytes);
        Assert.NotNull(PutPrecheck.Check(big.ToByteArray(), known, out _));
        Assert.Equal(PutOutcome.Refused, b.Check(big).Outcome);
    }

    [Fact]
    public void ARecordFromAnInvalidAdminNeverDecidesAMailDrop()
    {
        var (t, b) = Setup();
        Put(b, t.AdminRecord(admin: t.Admin2));
        Put(b, t.KeyRevocation(t.Admin2, t.Admin)); // rule 2: Admin2 is out, but may still store
        var rogueKey = new TestSigner();
        t.Identities["node-b"] = rogueKey;
        Assert.Equal(PutOutcome.Stored, Put(b, t.NodeRecordBy(t.Admin2, "node-b", Messaging.V1.DeviceKind.Node, "n6sia6tfe732nvp7jrq5", Nk2, 99)));
        var revokeRogue = t.Admin.Sign(RecordType.Revocation, new RevocationRecord { Scope = "scope-a", KeyId = ByteString.CopyFrom(rogueKey.KeyId) });
        Assert.Equal(PutOutcome.Stored, Put(b, revokeRogue));
        Assert.NotNull(b.State.ValidNode("node-b")); // the valid admin's record still stands
        Assert.Empty(StoredRosterSource.ToSnapshot("scope-a", b.State).RevokedMail);
    }

    private static PutOutcome Put(RosterBook b, SignedRecord r)
    {
        var (v, o) = b.Check(r);
        if (v.Ok && o == PutOutcome.Stored)
        {
            b.Set(v.Key, b.Revision + 1, r);
        }

        return o;
    }

    private static (TestRoster T, RosterBook B) Setup(TestRoster? existing = null)
    {
        var t = existing ?? new TestRoster("scope-a");
        var b = new RosterBook(t.Verifier());
        Put(b, t.ScopeRecord("node-a"));
        Put(b, t.AdminRecord());
        Put(b, t.NodeRecord("node-a", "zan6augvpjvs42mxeb4c", Nk1, "hub"));
        Put(b, t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk2));
        return (t, b);
    }
}
