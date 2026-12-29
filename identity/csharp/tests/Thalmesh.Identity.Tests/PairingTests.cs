using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

public class PairingTests
{
    private const string Scope = "scope-a";
    private const long Now = 1_000_000;

    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey hub = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey device = IdentityPrivateKey.Generate();

    [Fact]
    public void FullPairingEnrolsTheDeviceAndAHighSAdminSignatureIsNormalised()
    {
        var request = Request("node-b", device.PublicKey);
        var join = DeviceJoin.Create(request);
        var approval = Approval.Begin(join.Commitment, root.PublicKey.KeyId, admin.PublicKey.KeyId);
        var (_, deviceSas) = join.Reveal(approval.Challenge);
        var (parsed, approverSas) = approval.Finish(join.Raw);
        Assert.Equal(deviceSas, approverSas);

        var signer = new HighSSigner(admin);
        var node = ApproverRecords.NodeRecord(signer, parsed, new Grant(["worker"], [], [], Now));
        var signed = ApproverRecords.Bundle(signer, root.PublicKey, node, HubRecords(), "ca/scope.pem");
        var joined = join.Complete(signed, Now);
        Assert.Equal("node-b", joined.Node.Record.NodeId);
        Assert.Equal(["hub-a"], joined.Hubs.Select(h => h.Record.NodeId));

        var changed = signed.Clone();
        changed.Bundle = ByteString.CopyFrom([.. signed.Bundle.ToByteArray(), 0x22, 0x01, (byte)'x']);
        Assert.Throws<PairingException>(() => DeviceJoin.Create(request).Complete(changed, Now));
    }

    [Fact]
    public void TheHubCaTravelsInTheSignedBundleAndItsChangeIsRefused()
    {
        var request = Request("node-b", device.PublicKey);
        var join = DeviceJoin.Create(request);
        var approval = Approval.Begin(join.Commitment, root.PublicKey.KeyId, admin.PublicKey.KeyId);
        join.Reveal(approval.Challenge);
        var (parsed, _) = approval.Finish(join.Raw);
        var node = ApproverRecords.NodeRecord(admin, parsed, new Grant(["worker"], [], [], Now));
        var ca = CertPem(isCa: true);

        var signed = ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty, ca);

        Assert.Equal(ca, JoinBundle.Parser.ParseFrom(signed.Bundle).HubCaPem.ToByteArray());
        Assert.Empty(JoinBundle.Parser.ParseFrom(ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty).Bundle).HubCaPem);
        join.Complete(signed, Now);

        // Control: the same re-serialisation without a change still completes.
        var bundle = JoinBundle.Parser.ParseFrom(signed.Bundle);
        var unchanged = signed.Clone();
        unchanged.Bundle = bundle.ToByteString();
        join.Complete(unchanged, Now);

        bundle.HubCaPem = ByteString.CopyFrom(CertPem(isCa: true));
        var changed = signed.Clone();
        changed.Bundle = bundle.ToByteString();
        Assert.Throws<PairingException>(() => join.Complete(changed, Now));
    }

    [Fact]
    public void TheApproverRefusesAHubCaThatIsNotMadeOnlyOfCaCertificates()
    {
        var request = Request("node-b", device.PublicKey);
        var node = ApproverRecords.NodeRecord(admin, request, new Grant(["worker"], [], [], Now));
        var ca = CertPem(isCa: true);
        var leaf = CertPem(isCa: false);

        byte[] good = [.. ca, .. ca, .. "\n "u8];
        ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty, good);
        var text = Encoding.ASCII.GetString(ca);
        ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty, Encoding.ASCII.GetBytes(text.Replace("\n", "\r\n")));
        var onBeginLine = text.Replace("-----BEGIN CERTIFICATE-----\n", "-----BEGIN CERTIFICATE-----AAAA\n");
        var indented = "  " + text.TrimEnd().Replace("\n", "\n  ") + "\n";
        List<byte[]> bad =
        [
            leaf, [.. ca, .. leaf], [.. "junk\n"u8, .. ca], [.. ca, .. "junk"u8], "not pem"u8.ToArray(),
            Encoding.ASCII.GetBytes("  " + text), Encoding.ASCII.GetBytes(indented), Encoding.ASCII.GetBytes(onBeginLine),
            Pem([.. Der(ca), 0x00]), // a byte after the certificate, which Go's parser refuses
            CertPem(isCa: true, twice: true), // basicConstraints twice, which Go's parser refuses
            Version1(Der(ca)), // extensions in a v1 certificate, which Go and Swift do not read
            "-----BEGIN CERTIFICATE-----\n!!!!\n-----END CERTIFICATE-----\n"u8.ToArray(),
        ];

        // Controls: the same certificates without the one defect pass, so each case above fails for its defect.
        ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty, Pem(Der(ca)));
        ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty, CertPem(isCa: true, twice: true, rename: false));
        foreach (var pem in bad)
        {
            Assert.Throws<ArgumentException>(() => ApproverRecords.Bundle(admin, root.PublicKey, node, HubRecords(), string.Empty, pem));
        }
    }

    private static byte[] Der(byte[] pem) => Convert.FromBase64String(string.Concat(
        Encoding.ASCII.GetString(pem).Split('\n').Where(l => l.Length > 0 && !l.StartsWith("-----", StringComparison.Ordinal))));

    private static byte[] Pem(byte[] der) => Encoding.ASCII.GetBytes(new string(PemEncoding.Write("CERTIFICATE", der)) + "\n");

    // The version field [0] { INTEGER 2 } (A0 03 02 01 02) set to INTEGER 0, the same length.
    private static byte[] Version1(byte[] der)
    {
        var at = der.AsSpan().IndexOf(new byte[] { 0xA0, 0x03, 0x02, 0x01, 0x02 });
        Assert.True(at > 0);
        der[at + 4] = 0x00;
        return Pem(der);
    }

    private static byte[] CertPem(bool isCa, bool twice = false, bool rename = true)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256);
        var constraints = new X509BasicConstraintsExtension(isCa, false, 0, true);
        request.CertificateExtensions.Add(constraints);
        if (twice)
        {
            // .NET refuses an extension twice, so the second goes in under 2.5.29.99 and is renamed in the DER below.
            request.CertificateExtensions.Add(new X509Extension("2.5.29.99", constraints.RawData, true));
        }

        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        if (!twice || !rename)
        {
            return Encoding.ASCII.GetBytes(cert.ExportCertificatePem() + "\n");
        }

        // OID 2.5.29.99 is 06 03 55 1D 63; basicConstraints, 2.5.29.19, is 06 03 55 1D 13. The signature no longer
        // verifies, which the check does not look at: it must refuse the duplicate on its own.
        var der = cert.RawData;
        var at = der.AsSpan().IndexOf(new byte[] { 0x06, 0x03, 0x55, 0x1D, 0x63 });
        Assert.True(at > 0);
        der[at + 4] = 0x13;
        return Pem(der);
    }

    [Fact]
    public void ChallengeNeedsA16ByteAdminKeyId()
    {
        var join = DeviceJoin.Create(Request("node-b", device.PublicKey));
        var challenge = Approval.Begin(join.Commitment, root.PublicKey.KeyId, admin.PublicKey.KeyId).Challenge.Clone();
        challenge.AdminKeyId = ByteString.CopyFrom(new byte[15]);
        Assert.Throws<PairingException>(() => join.Reveal(challenge));
    }

    [Fact]
    public void ApproverRefusesAnotherScopeAndAnEnrolledNodeUnlessReEnrolling()
    {
        var enrolled = NodeFor("node-b", device.PublicKey);
        var roster = RosterWith(enrolled);
        var other = Request("node-b", device.PublicKey);
        other.Scope = "scope-b";
        Assert.Throws<PairingException>(() => ApproverRecords.CheckRequest(roster, other, reEnrol: false));

        var again = Request("node-b", IdentityPrivateKey.Generate().PublicKey);
        Assert.Throws<PairingException>(() => ApproverRecords.CheckRequest(roster, again, reEnrol: false));
        var fresh = Request("node-c", IdentityPrivateKey.Generate().PublicKey);
        fresh.NatsUser = "U" + new string('C', 55);
        Assert.Null(ApproverRecords.CheckRequest(roster, fresh, reEnrol: false));

        var old = ApproverRecords.CheckRequest(roster, again, reEnrol: true)!;
        var revocation = ApproverRecords.ReEnrolRevocation(admin, old, Now);
        var after = RosterLoader.Load(new RootKey(Scope, root.PublicKey), [.. BaseRecords(), enrolled, revocation], Now).Roster;
        Assert.True(after.IsRevoked(old.KeyId));
        Assert.False(after.TryGetNode("node-b", out _));
    }

    private static JoinRequest Request(string nodeId, IdentityPublicKey key) => new()
    {
        Scope = Scope,
        NodeId = nodeId,
        Kind = DeviceKind.Node,
        IdentityPublicKey = ByteString.CopyFrom(key.ToBytes()),
        NatsUser = "U" + new string('B', 55),
        Mailbox = MailboxId.New(),
        DeviceNonce = ByteString.CopyFrom(new byte[16]),
    };

    private List<SignedRecord> BaseRecords() =>
    [
        RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Hubs = { "hub-a" }, Version = 1 }),
        RosterRecords.Sign(root, RecordType.Admin, new AdminRecord { Scope = Scope, AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()), KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span) }),
    ];

    private List<SignedRecord> HubRecords()
    {
        var hubRequest = Request("hub-a", hub.PublicKey);
        hubRequest.NatsUser = "U" + new string('H', 55);
        return [.. BaseRecords(), ApproverRecords.NodeRecord(admin, hubRequest, new Grant(["hub"], ["nats-leaf://hub-a"], [], Now - 10))];
    }

    private SignedRecord NodeFor(string nodeId, IdentityPublicKey key) =>
        ApproverRecords.NodeRecord(admin, Request(nodeId, key), new Grant([], [], [], Now - 5));

    private ScopeRoster RosterWith(SignedRecord node) =>
        RosterLoader.Load(new RootKey(Scope, root.PublicKey), [.. BaseRecords(), node], Now).Roster;
}
