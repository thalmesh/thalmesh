using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;
using Xunit;

namespace Thalmesh.Identity.Tests;

public sealed class LeaseSignerTests
{
    private const string Scope = "scope-a";
    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey nodeA = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey nodeB = IdentityPrivateKey.Generate();
    private readonly List<SignedRecord> records = [];

    public LeaseSignerTests()
    {
        records.Add(RosterRecords.Sign(root, RecordType.Admin, new AdminRecord
        {
            Scope = Scope,
            AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()),
            KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span),
        }));
        records.Add(Node("node-a", nodeA, "mailboxaaaaaaaaaaaaa", 'A', "hub"));
        records.Add(Node("node-b", nodeB, "mailboxbbbbbbbbbbbbb", 'B'));
    }

    [Fact]
    public void SignsOnlyItsOwnLeaseForAnAllowedRole()
    {
        var roster = Load();
        var signer = new LeaseSigner(nodeA, Scope, "node-a", () => 777);
        var signed = signer.Sign(new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-a", Epoch = 4, RenewedAtUnixMs = 1 }, roster);
        Assert.Equal(RecordType.Lease, signed.Type);
        Assert.True(roster.TryVerifyLease(signed, out var lease));
        Assert.Equal(4UL, lease.Epoch);
        Assert.Equal(777, lease.RenewedAtUnixMs);

        Refused(signer, roster, new LeaseRecord { Scope = "scope-b", Role = "hub", HolderNode = "node-a", Epoch = 1 }, LeaseRefusal.OtherScope);
        Refused(signer, roster, new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-b", Epoch = 1 }, LeaseRefusal.OtherHolder);
        Refused(signer, roster, new LeaseRecord { Scope = Scope, Role = "assistant", HolderNode = "node-a", Epoch = 1 }, LeaseRefusal.RoleNotAllowed);
        var wrongKey = new LeaseSigner(nodeB, Scope, "node-a", () => 777);
        Refused(wrongKey, roster, new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-a", Epoch = 1 }, LeaseRefusal.NotEnrolled);
    }

    [Fact]
    public void ARevokedNodeSignsNothing()
    {
        records.Add(RosterRecords.Sign(admin, RecordType.Revocation, new RevocationRecord
        {
            Scope = Scope,
            KeyId = ByteString.CopyFrom(nodeA.PublicKey.KeyId.Span),
            NodeId = "node-a",
        }));
        var signer = new LeaseSigner(nodeA, Scope, "node-a", () => 777);
        Refused(signer, Load(), new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-a", Epoch = 1 }, LeaseRefusal.NotEnrolled);
    }

    [Fact]
    public void RefusesEpochZeroAndKeepsRenewalsRising()
    {
        var roster = Load();
        var clock = 1000L;
        var signer = new LeaseSigner(nodeA, Scope, "node-a", () => clock);
        Refused(signer, roster, new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-a" }, LeaseRefusal.BadEpoch);
        var request = new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-a", Epoch = 1 };
        Assert.True(roster.TryVerifyLease(signer.Sign(request, roster), out var first));
        clock = 400;
        Assert.True(roster.TryVerifyLease(signer.Sign(request, roster), out var second));
        Assert.Equal(first.RenewedAtUnixMs + 1, second.RenewedAtUnixMs);
        clock = 0;
        Refused(signer, roster, request, LeaseRefusal.BadClock);
    }

    [Fact]
    public void RenewalsStayWithinTwoMinutesOfTheClock()
    {
        var roster = Load();
        const long baseTime = 1_800_000_000_000;
        var now = baseTime + 120_000;
        var signer = new LeaseSigner(nodeA, Scope, "node-a", () => now);
        var request = new LeaseRecord { Scope = Scope, Role = "hub", HolderNode = "node-a", Epoch = 1 };
        signer.Sign(request, roster);
        now = baseTime; // the last renewed_at is now exactly two minutes ahead
        Refused(signer, roster, request, LeaseRefusal.TooFarAhead);
        now = baseTime + 1;
        Assert.True(roster.TryVerifyLease(signer.Sign(request, roster), out var lease));
        Assert.Equal(baseTime + 120_001, lease.RenewedAtUnixMs);
    }

    private static void Refused(LeaseSigner signer, ScopeRoster roster, LeaseRecord request, LeaseRefusal reason)
    {
        var e = Assert.Throws<LeaseRefusedException>(() => signer.Sign(request, roster));
        Assert.Equal(reason, e.Reason);
    }

    private ScopeRoster Load() => RosterLoader.Load(new RootKey(Scope, root.PublicKey), records, 0).Roster;

    private SignedRecord Node(string id, IdentityPrivateKey key, string mailbox, char user, params string[] roles)
    {
        var record = new NodeRecord
        {
            Scope = Scope,
            NodeId = id,
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(key.PublicKey.ToBytes()),
            KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
            Mailbox = mailbox,
            NatsUser = "U" + new string(user, 55),
        };
        record.RolesAllowed.AddRange(roles);
        return RosterRecords.Sign(admin, RecordType.Node, record);
    }
}
