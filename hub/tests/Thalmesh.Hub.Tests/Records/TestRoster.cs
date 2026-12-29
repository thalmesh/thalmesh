using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>A scope's signing keys and correctly signed records for tests: a root, two admins, and nodes.</summary>
internal sealed class TestRoster(string scope)
{
    public string Scope { get; } = scope;

    public TestSigner Root { get; } = new();

    public TestSigner Admin { get; } = new();

    public TestSigner Admin2 { get; } = new();

    public Dictionary<string, TestSigner> Identities { get; } = [];

    public RecordVerifier Verifier() => new(Scope, Root.Point);

    public SignedRecord ScopeRecord(params string[] hubs) => Root.Sign(RecordType.Scope, new ScopeRecord
    {
        Scope = Scope,
        RootPublicKey = ByteString.CopyFrom(Root.Point),
        Hubs = { hubs },
        Version = 1,
        IssuedAtUnixMs = 1,
    });

    public SignedRecord AdminRecord(string natsUser = "", TestSigner? admin = null) => Root.Sign(RecordType.Admin, new AdminRecord
    {
        Scope = Scope,
        AdminPublicKey = ByteString.CopyFrom((admin ?? Admin).Point),
        KeyId = ByteString.CopyFrom((admin ?? Admin).KeyId),
        Label = "test admin",
        IssuedAtUnixMs = 1,
        NatsUser = natsUser,
    });

    public SignedRecord NodeRecord(string id, string mailbox, string nkey, params string[] roles) =>
        NodeRecordBy(Admin, id, DeviceKind.Node, mailbox, nkey, 1, roles);

    public SignedRecord NodeRecord(string id, DeviceKind kind, string mailbox, string nkey, params string[] roles) =>
        NodeRecordBy(Admin, id, kind, mailbox, nkey, 1, roles);

    /// <summary>A NodeRecord signed by the given admin (or root), with an explicit enrolment time.</summary>
    public SignedRecord NodeRecordBy(TestSigner signer, string id, DeviceKind kind, string mailbox, string nkey, long enrolledAt, params string[] roles)
    {
        var identity = Identities.TryGetValue(id, out var k) ? k : Identities[id] = new TestSigner();
        return signer.Sign(RecordType.Node, new NodeRecord
        {
            Scope = Scope,
            NodeId = id,
            Kind = kind,
            IdentityPublicKey = ByteString.CopyFrom(identity.Point),
            KeyId = ByteString.CopyFrom(identity.KeyId),
            Mailbox = mailbox,
            NatsUser = nkey,
            RolesAllowed = { roles },
            EnrolledAtUnixMs = enrolledAt,
        });
    }

    /// <summary>An epoch key record for node, signed by signer's identity key (normally the node's own).</summary>
    public SignedRecord EpochRecord(string node, string signer, long createdAt = 2)
    {
        var key = new TestSigner().Point;
        return Identities[signer].Sign(RecordType.EpochKey, new EpochKeyRecord
        {
            Scope = Scope,
            NodeId = node,
            EpochKeyId = ByteString.CopyFrom(P256.EpochKeyId(key)),
            PublicKey = ByteString.CopyFrom(key),
            CreatedAtUnixMs = createdAt,
        });
    }

    public SignedRecord Revocation(string node, string mailbox, string nkey, TestSigner? signer = null) => (signer ?? Admin).Sign(RecordType.Revocation, new RevocationRecord
    {
        Scope = Scope,
        KeyId = ByteString.CopyFrom(Identities[node].KeyId),
        NodeId = node,
        Reason = RevocationReason.Compromised,
        RevokedAtUnixMs = 3,
        NatsUser = nkey,
        Mailbox = mailbox,
    });

    /// <summary>The root (or another signer) revoking a signing key, e.g. an admin's.</summary>
    public SignedRecord KeyRevocation(TestSigner key, TestSigner? signer = null) => (signer ?? Root).Sign(RecordType.Revocation, new RevocationRecord
    {
        Scope = Scope,
        KeyId = ByteString.CopyFrom(key.KeyId),
        Reason = RevocationReason.Retired,
        RevokedAtUnixMs = 3,
    });

    public SignedRecord Lease(string role, string holder, ulong epoch, long renewedAt = 4) => Identities[holder].Sign(RecordType.Lease, new LeaseRecord
    {
        Scope = Scope,
        Role = role,
        HolderNode = holder,
        Epoch = epoch,
        RenewedAtUnixMs = renewedAt,
    });
}
