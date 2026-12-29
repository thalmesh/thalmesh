using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

/// <summary>Rule A2 on an admin's nats_user and duplicate records, and N4 against an admin's NATS user.</summary>
public class AdminRecordTests
{
    private const string Scope = "scope-a";
    private const long Now = 1_000_000;

    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();

    [Fact]
    public void AnAdminUserThatIsNotAnNkeyIsRejected()
    {
        var result = Load(AdminRecord(IdentityPrivateKey.Generate(), "not-an-nkey", "x"));
        Assert.Equal([(2, "A2")], Rules(result));
    }

    [Fact]
    public void OfSeveralRecordsForOneAdminTheOneWithMoreFieldsIsKept()
    {
        var key = IdentityPrivateKey.Generate();
        var user = "U" + new string('M', 55);
        var result = Load(AdminRecord(key, user, "x"), AdminRecord(key, string.Empty, "x"));
        Assert.Equal([(3, "A2")], Rules(result));
        Assert.True(result.Roster.IsAdmin(key.PublicKey.KeyId));
        Assert.Equal([user], result.Roster.AdminNatsUsers());
    }

    [Fact]
    public void TwoAdminsSharingAUserAreBothRejected()
    {
        var user = "U" + new string('M', 55);
        var a = IdentityPrivateKey.Generate();
        var result = Load(AdminRecord(a, user, "x"), AdminRecord(IdentityPrivateKey.Generate(), user, "x"));
        Assert.Equal([(2, "A2"), (3, "A2")], Rules(result));
        Assert.False(result.Roster.IsAdmin(a.PublicKey.KeyId));
        Assert.False(result.Roster.IsKnownAdmin(a.PublicKey.KeyId));
    }

    [Fact]
    public void ANodeClaimingAnAdminsUserIsRejectedAndTheAdminStays()
    {
        var user = "U" + new string('M', 55);
        var a = IdentityPrivateKey.Generate();
        var node = new JoinRequest
        {
            Scope = Scope,
            NodeId = "node-m",
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(IdentityPrivateKey.Generate().PublicKey.ToBytes()),
            NatsUser = user,
            Mailbox = MailboxId.New(),
        };
        var result = Load(AdminRecord(a, user, "x"), ApproverRecords.NodeRecord(admin, node, new Grant([], [], [], Now - 5)));
        Assert.Equal([(3, "N4")], Rules(result));
        Assert.True(result.Roster.IsAdmin(a.PublicKey.KeyId));
    }

    [Fact]
    public void OfSeveralRecordsForOneAdminTheLaterIssuedAtIsKeptEvenWithFewerFields()
    {
        var key = IdentityPrivateKey.Generate();
        var user = "U" + new string('M', 55);
        var result = Load(AdminRecord(key, user, "x", 1), AdminRecord(key, string.Empty, string.Empty, 2));
        Assert.Equal([(2, "A2")], Rules(result));
        Assert.Empty(result.Roster.AdminNatsUsers());
    }

    [Fact]
    public void ARootRevokedAdminDoesNotCountForNatsUserUniqueness()
    {
        var user = "U" + new string('M', 55);
        var old = IdentityPrivateKey.Generate();
        var fresh = IdentityPrivateKey.Generate();
        var revocation = RosterRecords.Sign(root, RecordType.Revocation, new RevocationRecord
        {
            Scope = Scope,
            KeyId = ByteString.CopyFrom(old.PublicKey.KeyId.Span),
        });
        var result = Load(AdminRecord(old, user, "x"), AdminRecord(fresh, user, "x"), revocation);
        Assert.Equal([(2, "A3")], Rules(result));
        Assert.True(result.Roster.IsAdmin(fresh.PublicKey.KeyId));
    }

    [Fact]
    public void ARootRevokedAdminWithAUserNoOtherAdminHasDoesNotBreakTheLoad()
    {
        var retired = IdentityPrivateKey.Generate();
        var revoke = RosterRecords.Sign(root, RecordType.Revocation, new RevocationRecord
        {
            Scope = Scope,
            KeyId = ByteString.CopyFrom(retired.PublicKey.KeyId.Span),
        });
        var result = Load(AdminRecord(retired, "U" + new string('R', 55), "x"), revoke);
        Assert.False(result.Roster.IsAdmin(retired.PublicKey.KeyId));
        Assert.True(result.Roster.IsRevoked(retired.PublicKey.KeyId));
    }

    private static List<(int Index, string Rule)> Rules(LoadResult result)
    {
        return result.Rejected.OrderBy(r => r.Index).Select(r => (r.Index, r.Rule)).ToList();
    }

    private SignedRecord AdminRecord(IdentityPrivateKey key, string user, string label, long issuedAt = 0)
    {
        return RosterRecords.Sign(root, RecordType.Admin, new AdminRecord
        {
            Scope = Scope,
            AdminPublicKey = ByteString.CopyFrom(key.PublicKey.ToBytes()),
            KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
            NatsUser = user,
            Label = label,
            IssuedAtUnixMs = issuedAt,
        });
    }

    /// <summary>Loads the scope record, the approving admin, then the given records (indexes 2 and up).</summary>
    private LoadResult Load(params SignedRecord[] records)
    {
        List<SignedRecord> all =
        [
            RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Version = 1 }),
            AdminRecord(admin, string.Empty, string.Empty),
            .. records,
        ];
        return RosterLoader.Load(new RootKey(Scope, root.PublicKey), all, Now);
    }
}
