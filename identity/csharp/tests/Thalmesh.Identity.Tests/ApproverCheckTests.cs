using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

/// <summary>The approver's request check beyond the shared vectors: what is claimed, what is revoked, and the exception it throws.</summary>
public class ApproverCheckTests
{
    private const string Scope = "scope-a";
    private const long Now = 1_000_000;

    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey device = IdentityPrivateKey.Generate();

    [Fact]
    public void ARequestCopyingAnotherNodesClaimIsRefusedAsClaimTaken()
    {
        var roster = RosterWith(Request("node-b", device.PublicKey, 'B'));
        var stolenKey = Request("node-n", device.PublicKey, 'N');
        var stolenMailbox = Request("node-n", IdentityPrivateKey.Generate().PublicKey, 'N');
        stolenMailbox.Mailbox = roster.Nodes()[0].Record.Mailbox;
        var stolenUser = Request("node-n", IdentityPrivateKey.Generate().PublicKey, 'B');
        foreach (var request in new[] { stolenKey, stolenMailbox, stolenUser })
        {
            Assert.Equal(RequestRefusal.ClaimTaken, Refusal(roster, request, reEnrol: false));
        }

        Assert.Null(ApproverRecords.CheckRequest(roster, Request("node-n", IdentityPrivateKey.Generate().PublicKey, 'N'), reEnrol: false));
    }

    [Fact]
    public void ARequestCopyingAHubsPeerUserOrAnAdminsUserIsRefused()
    {
        var peer = "U" + new string('P', 55);
        var adminUser = "U" + new string('M', 55);
        var hub = Request("hub-a", device.PublicKey, 'H');
        var records = new List<SignedRecord>
        {
            RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Version = 1 }),
            RosterRecords.Sign(root, RecordType.Admin, new AdminRecord { Scope = Scope, AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()), KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span), NatsUser = adminUser }),
            ApproverRecords.NodeRecord(admin, hub, new Grant(["hub"], ["nats-leaf://hub-a"], [], Now - 5, peer)),
        };
        var roster = RosterLoader.Load(new RootKey(Scope, root.PublicKey), records, Now).Roster;
        Assert.True(roster.TryGetNode("hub-a", out var node));
        Assert.Equal(peer, node.Record.PeerNatsUser);
        foreach (var user in new[] { peer, adminUser })
        {
            var request = Request("node-n", IdentityPrivateKey.Generate().PublicKey, 'N');
            request.NatsUser = user;
            Assert.Equal(RequestRefusal.ClaimTaken, Refusal(roster, request, reEnrol: false));
        }
    }

    [Fact]
    public void ReEnrolmentNeedsANewKeyButMayKeepItsOwnMailboxAndUser()
    {
        var roster = RosterWith(Request("node-b", device.PublicKey, 'B'));
        var same = Request("node-b", device.PublicKey, 'B');
        Assert.Equal(RequestRefusal.SameKey, Refusal(roster, same, reEnrol: true));
        Assert.Equal(RequestRefusal.NodeExists, Refusal(roster, same, reEnrol: false));

        var newKey = Request("node-b", IdentityPrivateKey.Generate().PublicKey, 'B');
        Assert.NotNull(ApproverRecords.CheckRequest(roster, newKey, reEnrol: true));
    }

    [Fact]
    public void ABadIdentityKeyIsAPairingExceptionWithoutARefusal()
    {
        var roster = RosterWith(Request("node-b", device.PublicKey, 'B'));
        var bad = Request("node-n", device.PublicKey, 'N');
        bad.IdentityPublicKey = ByteString.CopyFrom(new byte[65]);
        var error = Assert.Throws<PairingException>(() => ApproverRecords.CheckRequest(roster, bad, reEnrol: false));
        Assert.Null(error.Refusal);
    }

    private static RequestRefusal? Refusal(ScopeRoster roster, JoinRequest request, bool reEnrol)
    {
        return Assert.Throws<PairingException>(() => ApproverRecords.CheckRequest(roster, request, reEnrol)).Refusal;
    }

    private static JoinRequest Request(string nodeId, IdentityPublicKey key, char user) => new()
    {
        Scope = Scope,
        NodeId = nodeId,
        Kind = DeviceKind.Node,
        IdentityPublicKey = ByteString.CopyFrom(key.ToBytes()),
        NatsUser = "U" + new string(user, 55),
        Mailbox = MailboxId.New(),
        DeviceNonce = ByteString.CopyFrom(new byte[16]),
    };

    private ScopeRoster RosterWith(JoinRequest node)
    {
        return RosterLoader.Load(new RootKey(Scope, root.PublicKey), [
            RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Version = 1 }),
            RosterRecords.Sign(root, RecordType.Admin, new AdminRecord { Scope = Scope, AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()), KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span) }),
            ApproverRecords.NodeRecord(admin, node, new Grant([], [], [], Now - 5)),
        ], Now).Roster;
    }
}
