using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

/// <summary>
/// V4 with several node records carrying the revoked key: the fields a root revocation sets must all equal those of
/// one record that a valid admin signed; records from anyone else are not looked at.
/// </summary>
public class RevocationFieldsTests
{
    private const string Scope = "scope-a";
    private const long Now = 1_000_000;

    private static readonly (string Node, string Mailbox, string User) A = ("node-a", "mailboxaaaaaaa", "U" + new string('A', 55));
    private static readonly (string Node, string Mailbox, string User) B = ("node-b", "mailboxbbbbbbb", "U" + new string('B', 55));
    private static readonly (string Node, string Mailbox, string User) C = ("node-c", "mailboxccccccc", "U" + new string('C', 55));

    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey rogue = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey key = IdentityPrivateKey.Generate();

    public static TheoryData<string, string, string, bool> Revocations() => new()
    {
        { string.Empty, string.Empty, string.Empty, true },
        { A.Node, string.Empty, string.Empty, true },
        { string.Empty, A.Mailbox, A.User, true },
        { B.Node, B.Mailbox, B.User, true },
        { A.Node, B.Mailbox, string.Empty, false }, // each field matches some record, but no one record has both
        { string.Empty, A.Mailbox, B.User, false },
        { C.Node, string.Empty, string.Empty, false }, // only a record the rogue signed has it
        { "node-x", string.Empty, string.Empty, false },
    };

    [Theory]
    [MemberData(nameof(Revocations))]
    public void ARootRevocationCountsWhenOneAdminSignedRecordHasEveryFieldItSets(string node, string mailbox, string user, bool counts)
    {
        var result = Load(Carrier(admin, A), Carrier(admin, B), Carrier(rogue, C), Revocation(node, mailbox, user));
        Assert.Equal(counts, result.Roster.IsRevoked(key.PublicKey.KeyId));
    }

    [Fact]
    public void AKeyThatOnlyARogueRecordCarriesIsRevokedWhateverTheFields()
    {
        var result = Load(Carrier(rogue, C), Revocation("node-x", string.Empty, string.Empty));
        Assert.True(result.Roster.IsRevoked(key.PublicKey.KeyId));
    }

    private SignedRecord Carrier(IdentityPrivateKey signer, (string Node, string Mailbox, string User) fields) =>
        RosterRecords.Sign(signer, RecordType.Node, new NodeRecord
        {
            Scope = Scope,
            NodeId = fields.Node,
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(key.PublicKey.ToBytes()),
            KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
            Mailbox = fields.Mailbox,
            NatsUser = fields.User,
            EnrolledAtUnixMs = 1,
        });

    private SignedRecord Revocation(string node, string mailbox, string user) =>
        RosterRecords.Sign(root, RecordType.Revocation, new RevocationRecord
        {
            Scope = Scope,
            KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
            NodeId = node,
            Mailbox = mailbox,
            NatsUser = user,
            Reason = RevocationReason.Compromised,
            RevokedAtUnixMs = 2,
        });

    private LoadResult Load(params SignedRecord[] records)
    {
        List<SignedRecord> all =
        [
            RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Version = 1 }),
            RosterRecords.Sign(root, RecordType.Admin, new AdminRecord
            {
                Scope = Scope,
                AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()),
                KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span),
            }),
            .. records,
        ];
        return RosterLoader.Load(new RootKey(Scope, root.PublicKey), all, Now);
    }
}
