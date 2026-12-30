using Google.Protobuf;
using Thalmesh.Agent.Crypto;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// A real scope built with step 3's library: a root, an admin, a hub node h1 and the given nodes, each with an
/// identity key and one epoch key in its own file store, all records signed as the contracts say. Every node gets
/// its own state folder with keys/&lt;scope&gt;/ as in contracts 1.2 and the roster records as a snapshot file.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
internal sealed class RealScope : IDisposable
{
    public const string Scope = "scope-a";
    private readonly IdentityPrivateKey root = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey admin = IdentityPrivateKey.Generate();
    private readonly IdentityPrivateKey adminB = IdentityPrivateKey.Generate();
    private readonly Dictionary<string, JoinRequest> requests = [];
    private readonly List<SignedRecord> records = [];
    private readonly Dictionary<string, IdentityPrivateKey> identities = [];

    public RealScope(IReadOnlyDictionary<string, string> mailboxes, long nowUnixMs, IReadOnlyDictionary<string, string[]>? roles = null)
    {
        Dir = Directory.CreateTempSubdirectory("thalmesh-agent-test-").FullName;
        records.Add(RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Hubs = { "h1" }, Version = 1 }));
        records.Add(RosterRecords.Sign(root, RecordType.Admin, new AdminRecord { Scope = Scope, AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()), KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span) }));
        records.Add(RosterRecords.Sign(root, RecordType.Admin, new AdminRecord { Scope = Scope, AdminPublicKey = ByteString.CopyFrom(adminB.PublicKey.ToBytes()), KeyId = ByteString.CopyFrom(adminB.PublicKey.KeyId.Span) }));
        AddNode("h1", MailboxId.New(), ["hub"], ["nats-leaf://127.0.0.1:7422"], nowUnixMs);
        foreach (var (node, mailbox) in mailboxes)
        {
            AddNode(node, mailbox, roles?.GetValueOrDefault(node) ?? [], [], nowUnixMs);
        }

        foreach (var node in mailboxes.Keys.Append("h1"))
        {
            new FileRosterSource(StateDir(node)).Write(Scope, records);
        }
    }

    public string Dir { get; }

    public IReadOnlyList<SignedRecord> Records => records;

    public RootKey Root => new(Scope, root.PublicKey);

    public string StateDir(string node) => Path.Combine(Dir, node);

    /// <summary>The verified rosters as node sees them, loaded from its snapshot.</summary>
    public IdentityRosters RostersOf(string node, TimeProvider clock, bool expectAllValid = true)
    {
        var rosters = new IdentityRosters([new RosterScope(Root, node)], new FileRosterSource(StateDir(node)), clock);
        var rejected = rosters.ReloadAll();
        if (expectAllValid)
        {
            Assert.All(rejected.Values, r => Assert.Empty(r));
        }

        return rosters;
    }

    /// <summary>The agent's crypto for node: its keys loaded from its state folder.</summary>
    public IdentityEnvelopeCrypto CryptoOf(string node, IdentityRosters rosters) =>
        new(rosters, new Dictionary<string, ScopeKeys> { [Scope] = ScopeKeys.Load(StateDir(node), Scope) });

    /// <summary>Adds a revocation of node's identity key, signed by the admin, to node viewer's snapshot.</summary>
    public void Revoke(string node, string viewer)
    {
        var view = RosterLoader.Load(Root, records, long.MaxValue / 2).Roster;
        Assert.True(view.TryGetNode(node, out var old));
        records.Add(ApproverRecords.ReEnrolRevocation(admin, old, 3_000));
        new FileRosterSource(StateDir(viewer)).Write(Scope, records);
    }

    /// <summary>A new epoch key record of node, signed by its identity key (the key itself is not kept).</summary>
    public SignedRecord NewEpochRecord(string node, long createdAtUnixMs) =>
        EpochRotation.Record(identities[node], Scope, node, EpochKeyPair.Generate(createdAtUnixMs));

    /// <summary>A revocation of node's identity key, signed by the admin.</summary>
    public SignedRecord RevocationOf(string node)
    {
        var view = RosterLoader.Load(Root, records, long.MaxValue / 2).Roster;
        Assert.True(view.TryGetNode(node, out var old));
        return ApproverRecords.ReEnrolRevocation(admin, old, 3_000);
    }

    /// <summary>The first admin's key id (it signed every NodeRecord).</summary>
    public KeyId AdminA => admin.PublicKey.KeyId;

    /// <summary>The second admin's key (to sign records as that admin in tests).</summary>
    public IdentityPrivateKey AdminBKey => adminB;

    /// <summary>The scope's root key.</summary>
    public IdentityPrivateKey RootKey => root;

    /// <summary>The second admin's key id.</summary>
    public KeyId AdminB => adminB.PublicKey.KeyId;

    /// <summary>A revocation of key for node, signed by "root", "a" or "b".</summary>
    public SignedRecord Revocation(string signer, KeyId key, string node) => RosterRecords.Sign(
        signer switch { "root" => root, "a" => admin, _ => adminB },
        RecordType.Revocation,
        new RevocationRecord { Scope = Scope, KeyId = ByteString.CopyFrom(key.Span), NodeId = node, Reason = RevocationReason.Compromised, RevokedAtUnixMs = 4_000 });

    /// <summary>A scheduler claim for host, signed by "root", "a", "b" or a node.</summary>
    public SignedRecord Claim(string signer, string host, string role, ulong epoch) => RosterRecords.Sign(
        signer switch { "root" => root, "a" => admin, "b" => adminB, _ => identities[signer] },
        RecordType.SchedulerClaim,
        new SchedulerClaim { Scope = Scope, HostNodeId = host, SchedulerRole = role, Epoch = epoch, IssuedAtUnixMs = 4_000 });

    /// <summary>A claim record with these exact record bytes, signed by admin "a" or "b".</summary>
    public SignedRecord RawClaim(string signer, byte[] record)
    {
        var key = signer == "a" ? admin : adminB;
        var signed = RosterRecords.Sign(key, RecordType.SchedulerClaim, new SchedulerClaim());
        signed.Record = ByteString.CopyFrom(record);
        signed.Signature.Value = ByteString.CopyFrom(key.Sign(RosterRecords.Context, RosterRecords.SignatureInput(RecordType.SchedulerClaim, record)));
        return signed;
    }

    /// <summary>node's identity key (to sign records as that node in tests).</summary>
    public IdentityPrivateKey IdentityKey(string node) => identities[node];

    /// <summary>node's identity key id.</summary>
    public KeyId IdentityOf(string node) => identities[node].PublicKey.KeyId;

    /// <summary>node's NodeRecord signed again by "a" or "b" with the given enrolled_at.</summary>
    public SignedRecord NodeRecordBy(string signer, string node, long enrolledAt) =>
        ApproverRecords.NodeRecord(signer == "a" ? admin : adminB, requests[node], new Grant([], [], [], enrolledAt));

    /// <summary>admin "a" or "b" issued again by the root, with the given nats_user.</summary>
    public SignedRecord AdminReissue(string which, string natsUser, long issuedAt)
    {
        var key = which == "a" ? admin : adminB;
        return RosterRecords.Sign(root, RecordType.Admin, new AdminRecord
        {
            Scope = Scope,
            AdminPublicKey = ByteString.CopyFrom(key.PublicKey.ToBytes()),
            KeyId = ByteString.CopyFrom(key.PublicKey.KeyId.Span),
            IssuedAtUnixMs = issuedAt,
            NatsUser = natsUser,
        });
    }

    /// <summary>A NodeRecord for node with a new identity key claiming mailbox, signed by admin a (a conflicting claim, or a re-enrolment).</summary>
    public SignedRecord ClaimFor(string node, string mailbox, long enrolledAt = 2_000) => ClaimWithKey(node, mailbox, enrolledAt, out _);

    /// <summary>As <see cref="ClaimFor"/>, handing out the new identity key.</summary>
    public SignedRecord ClaimWithKey(string node, string mailbox, long enrolledAt, out IdentityPrivateKey identity, params string[] roles)
    {
        identity = IdentityPrivateKey.Generate();
        var request = new JoinRequest
        {
            Scope = Scope,
            NodeId = node,
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(identity.PublicKey.ToBytes()),
            NatsUser = Thalmesh.Agent.Tests.Node.TestNodeSettings.NewUser().Public,
            Mailbox = mailbox,
            DeviceNonce = ByteString.CopyFrom(new byte[16]),
        };
        return ApproverRecords.NodeRecord(admin, request, new Grant(roles, [], [], enrolledAt));
    }

    public void Dispose() => Directory.Delete(Dir, true);

    private void AddNode(string node, string mailbox, string[] roles, string[] hubUrls, long nowUnixMs)
    {
        var dir = Path.Combine(StateDir(node), "keys", Scope);
        Directory.CreateDirectory(dir);
        var identity = IdentityPrivateKey.Generate();
        identity.Save(Path.Combine(dir, "identity.key"));
        identities[node] = identity;
        var request = new JoinRequest
        {
            Scope = Scope,
            NodeId = node,
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(identity.PublicKey.ToBytes()),
            NatsUser = Thalmesh.Agent.Tests.Node.TestNodeSettings.NewUser().Public,
            Mailbox = mailbox,
            DeviceNonce = ByteString.CopyFrom(new byte[16]),
        };
        requests[node] = request;
        records.Add(ApproverRecords.NodeRecord(admin, request, new Grant(roles, hubUrls, [], nowUnixMs - 1000)));
        var epoch = EpochKeyPair.Generate(nowUnixMs - 1000);
        new EpochFileStore(Path.Combine(dir, "epoch")).Save(epoch);
        records.Add(EpochRotation.Record(identity, Scope, node, epoch));
    }
}
