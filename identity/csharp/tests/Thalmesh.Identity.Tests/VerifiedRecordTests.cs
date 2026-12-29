using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

/// <summary>
/// VerifiedRecord: only a record that verifies under the named key becomes one, nothing changed after the check
/// reaches the verified Load, and records verified under the wrong key give the same roster as the plain Load.
/// </summary>
public class VerifiedRecordTests
{
    private const string Scope = "scope-a";
    private const long Now = 1_000_000;

    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin2 = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey attacker = IdentityPrivateKey.Generate();

    private RootKey Root => new(Scope, root.PublicKey);

    [Fact]
    public void OnlyARecordThatVerifiesUnderTheNamedKeyBecomesOne()
    {
        var scope = ScopeRecord();
        Assert.True(VerifiedRecord.TryVerify(scope, root.PublicKey, out var ok));
        Assert.NotSame(scope, ok.Record);
        Assert.Equal(scope, ok.Record);
        Assert.False(VerifiedRecord.TryVerify(scope, admin.PublicKey, out _)); // another key

        var tampered = scope.Clone();
        var bytes = tampered.Record.ToByteArray();
        bytes[^1] ^= 1;
        tampered.Record = ByteString.CopyFrom(bytes);
        Assert.False(VerifiedRecord.TryVerify(tampered, root.PublicKey, out _)); // the signature no longer covers it
        Assert.Throws<ArgumentNullException>(() => VerifiedRecord.TryVerify(null!, root.PublicKey, out _));
        Assert.Throws<ArgumentNullException>(() => RosterLoader.Load(Root, new VerifiedRecord[] { null! }, Now));
    }

    [Fact]
    public void ChangingTheOriginalOrTheHandedOutRecordAfterTheCheckChangesNothing()
    {
        var originals = new List<SignedRecord> { ScopeRecord(), AdminRecord(admin) };
        var plain = RosterLoader.Load(Root, originals.Select(r => r.Clone()).ToList(), Now);
        var verified = originals.Select(r => VerifiedRecord.TryVerify(r, root.PublicKey, out var v) ? v : null!).ToList();

        // The caller rewrites its own record into an admin record for an attacker, and the scope record's type too.
        originals[1].Record = AdminRecord(attacker).Record;
        originals[0].Type = RecordType.Admin;
        // And it rewrites the copy it was handed.
        var handed = verified[1].Record;
        handed.Record = AdminRecord(attacker).Record;

        var after = RosterLoader.Load(Root, verified, Now);
        AssertSameRoster(plain, after);
        Assert.False(after.Roster.IsAdmin(attacker.PublicKey.KeyId));
    }

    [Fact]
    public void AWrappedBufferChangedAfterTheCheckChangesNothing()
    {
        var genuine = AdminRecord(admin);
        var buffer = genuine.Record.ToByteArray();
        var wrapped = new SignedRecord { Type = genuine.Type, Record = UnsafeByteOperations.UnsafeWrap(buffer), Signature = genuine.Signature };
        Assert.True(VerifiedRecord.TryVerify(wrapped, root.PublicKey, out var v));
        AdminRecord(attacker).Record.Span.CopyTo(buffer); // same length: only the key and key id bytes differ
        var after = RosterLoader.Load(Root, [Verify(ScopeRecord(), root), v], Now);
        Assert.True(after.Roster.IsAdmin(admin.PublicKey.KeyId));
        Assert.False(after.Roster.IsAdmin(attacker.PublicKey.KeyId));
    }

    [Fact]
    public void TryGetAdminHandsOutACopy()
    {
        var user = "U" + new string('M', 55);
        var result = RosterLoader.Load(Root, [Verify(ScopeRecord(), root), Verify(AdminRecord(admin, user), root)], Now);
        Assert.True(result.Roster.TryGetAdmin(admin.PublicKey.KeyId, out var a));
        a.NatsUser = "U" + new string('X', 55);
        Assert.Equal([user], result.Roster.AdminNatsUsers());
    }

    [Fact]
    public void RecordsVerifiedUnderTheWrongKeyGiveThePlainRoster()
    {
        var node = Node("node-a", admin);
        var byNodeKey = RosterRecords.Sign(node.Key, RecordType.Node, NodeRecord.Parser.ParseFrom(node.Signed.Record));
        var revokedAdminsNode = Node("node-r", admin2);
        var cases = new List<(SignedRecord Record, IIdentitySigner Signer)>
        {
            (ScopeRecord(), root),
            (AdminRecord(admin), root),
            (AdminRecord(admin2), root),
            (RosterRecords.Sign(admin, RecordType.Admin, Messaging.V1.AdminRecord.Parser.ParseFrom(AdminRecord(attacker).Record)), admin), // A1 wants the root
            (byNodeKey, node.Key), // N1 wants an admin
            (Revocation(admin2.PublicKey.KeyId, root), root), // admin2 is out ...
            (revokedAdminsNode.Signed, admin2), // ... so its node record does not count
            (Revocation(node.Key.PublicKey.KeyId, admin2), admin2), // a revocation by another (revoked) admin
            (node.Signed, admin),
            (Epoch(node.Key.PublicKey, "node-a", admin), admin), // E1 wants the node's own key
        };
        var records = cases.Select(c => c.Record).ToList();
        var plain = RosterLoader.Load(Root, records, Now);
        var verified = RosterLoader.Load(Root, cases.Select(c => Verify(c.Record, c.Signer)).ToList(), Now);
        AssertSameRoster(plain, verified, [admin.PublicKey.KeyId, admin2.PublicKey.KeyId, attacker.PublicKey.KeyId]);
        Assert.Equal(Rules(plain), Rules(verified));
        Assert.False(verified.Roster.IsAdmin(attacker.PublicKey.KeyId));
        Assert.True(verified.Roster.TryGetNode("node-a", out _));
        Assert.False(verified.Roster.TryGetNode("node-r", out _));
    }

    [Fact]
    public void ARevocationByAnAdminDoesNotFreeASharedAdminUser()
    {
        // B and C share a NATS user; admin A (not the root) revokes C. Only a root revocation frees a user (A2), so
        // both B and C stay refused on either path.
        var b = IdentityPrivateKey.Generate();
        var c = IdentityPrivateKey.Generate();
        var user = "U" + new string('S', 55);
        var cases = new List<(SignedRecord Record, IIdentitySigner Signer)>
        {
            (ScopeRecord(), root),
            (AdminRecord(admin), root),
            (AdminRecord(b, user), root),
            (AdminRecord(c, user), root),
            (Revocation(c.PublicKey.KeyId, admin), admin),
        };
        var plain = RosterLoader.Load(Root, cases.Select(x => x.Record).ToList(), Now);
        var verified = RosterLoader.Load(Root, cases.Select(x => Verify(x.Record, x.Signer)).ToList(), Now);
        AssertSameRoster(plain, verified, [admin.PublicKey.KeyId, b.PublicKey.KeyId, c.PublicKey.KeyId]);
        Assert.Equal(Rules(plain), Rules(verified));
        Assert.False(verified.Roster.IsAdmin(b.PublicKey.KeyId));
        Assert.False(verified.Roster.IsKnownAdmin(b.PublicKey.KeyId));
    }

    internal static void AssertSameRoster(LoadResult a, LoadResult b, IEnumerable<KeyId>? keys = null)
    {
        var x = a.Roster;
        var y = b.Roster;
        foreach (var k in keys ?? [])
        {
            Assert.Equal(x.IsKnownAdmin(k), y.IsKnownAdmin(k));
            Assert.Equal(x.InboxOfAdmin(k.ToString()), y.InboxOfAdmin(k.ToString()));
        }

        Assert.Equal(x.ScopeRecord, y.ScopeRecord);
        Assert.Equal(x.Admins(), y.Admins());
        Assert.Equal(x.AdminNatsUsers(), y.AdminNatsUsers());
        Assert.Equal(x.Nodes().Select(n => (n.Record, n.KeyId)), y.Nodes().Select(n => (n.Record, n.KeyId)));
        Assert.Equal(x.Hubs().Select(n => n.Record.NodeId), y.Hubs().Select(n => n.Record.NodeId));
        Assert.Equal(x.Revocations(), y.Revocations());
        foreach (var n in x.Nodes())
        {
            var hx = x.TryGetCurrentEpochKey(n.Record.NodeId, out var ex);
            var hy = y.TryGetCurrentEpochKey(n.Record.NodeId, out var ey);
            Assert.Equal(hx, hy);
            Assert.Equal(ex?.EpochKeyId, ey?.EpochKeyId);
        }
    }

    private static List<(int, string)> Rules(LoadResult r) => r.Rejected.OrderBy(x => x.Index).ThenBy(x => x.Rule, StringComparer.Ordinal).Select(x => (x.Index, x.Rule)).ToList();

    private static VerifiedRecord Verify(SignedRecord r, IIdentitySigner signer) =>
        VerifiedRecord.TryVerify(r, signer.PublicKey, out var v) ? v : throw new InvalidOperationException("does not verify");

    private SignedRecord ScopeRecord() => RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord
    {
        Scope = Scope,
        RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()),
        Version = 1,
    });

    private SignedRecord AdminRecord(IdentityPrivateKey key, string user = "") => RosterRecords.Sign(root, RecordType.Admin, new AdminRecord
    {
        Scope = Scope,
        AdminPublicKey = ByteString.CopyFrom(key.PublicKey.ToBytes()),
        KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
        NatsUser = user,
    });

    private SignedRecord Epoch(IdentityPublicKey nodeKey, string nodeId, IIdentitySigner signer)
    {
        var epoch = IdentityPrivateKey.Generate().PublicKey;
        return RosterRecords.Sign(signer, RecordType.EpochKey, new EpochKeyRecord
        {
            Scope = Scope,
            NodeId = nodeId,
            PublicKey = ByteString.CopyFrom(epoch.ToBytes()),
            EpochKeyId = ByteString.CopyFrom(nodeKey.KeyId.Span), // E1 refuses it before E2 looks at the id
            CreatedAtUnixMs = 5,
        });
    }

    private SignedRecord Revocation(KeyId key, IIdentitySigner signer) => RosterRecords.Sign(signer, RecordType.Revocation, new RevocationRecord
    {
        Scope = Scope,
        KeyId = ByteString.CopyFrom(key.Span),
    });

    private (SignedRecord Signed, IdentityPrivateKey Key) Node(string id, IIdentitySigner signer)
    {
        var key = IdentityPrivateKey.Generate();
        var record = new NodeRecord
        {
            Scope = Scope,
            NodeId = id,
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(key.PublicKey.ToBytes()),
            KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
            Mailbox = id.Replace("-", string.Empty, StringComparison.Ordinal) + "mailbox0000",
            NatsUser = "U" + new string(id[^1] == 'a' ? 'A' : 'B', 55),
            EnrolledAtUnixMs = 1,
        };
        return (RosterRecords.Sign(signer, RecordType.Node, record), key);
    }
}
