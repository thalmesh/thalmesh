using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>
/// The verified view of one scope's records. It is read-only; a change in the ROSTER bucket means a new
/// <see cref="RosterLoader"/>.
/// </summary>
public sealed class ScopeRoster
{
    private readonly Dictionary<string, NodeView> nodes = [];
    private readonly Dictionary<KeyId, string> byKey = [];
    private readonly Dictionary<string, RosterEpochKey> epochs = [];

    internal ScopeRoster(RootKey root)
    {
        Root = root;
    }

    /// <summary>The root this roster was verified against.</summary>
    public RootKey Root { get; }

    /// <summary>The scope id.</summary>
    public string Scope => Root.Scope;

    /// <summary>The valid scope record of the highest version, or null.</summary>
    public ScopeRecord? ScopeRecord { get; internal set; }

    internal Dictionary<KeyId, AdminKey> AdminKeys { get; } = [];

    internal Dictionary<KeyId, AdminKey> KnownAdminKeys { get; set; } = [];

    internal Dictionary<KeyId, RevocationRecord> RevokedKeys { get; } = [];

    /// <summary>The non-empty NATS users that valid revocations name.</summary>
    internal HashSet<string> NamedNatsUsers { get; } = new(StringComparer.Ordinal);

    /// <summary>The non-empty mailboxes that valid revocations name.</summary>
    internal HashSet<string> NamedMailboxes { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, HostClaim> HostClaims { get; } = new(StringComparer.Ordinal);

    /// <summary>The valid, unrevoked node with <paramref name="id"/>.</summary>
    public bool TryGetNode(string id, out NodeView node) => nodes.TryGetValue(id, out node!);

    /// <summary>The valid, unrevoked node whose identity key is <paramref name="keyId"/> (receiver rule 4).</summary>
    public bool TryGetByKeyId(KeyId keyId, out NodeView node)
    {
        if (byKey.TryGetValue(keyId, out var id))
        {
            node = nodes[id];
            return true;
        }

        node = null!;
        return false;
    }

    /// <summary>Every valid node, ordered by node id (ordinal).</summary>
    public IReadOnlyList<NodeView> Nodes()
    {
        return nodes.Values.OrderBy(n => n.Record.NodeId, StringComparer.Ordinal).ToList();
    }

    /// <summary>The newest valid epoch key of a valid node.</summary>
    public bool TryGetCurrentEpochKey(string nodeId, out RosterEpochKey key)
    {
        key = null!;
        return nodes.ContainsKey(nodeId) && epochs.TryGetValue(nodeId, out key!);
    }

    /// <summary>The scope record's hubs that are valid nodes, in its order.</summary>
    public IReadOnlyList<NodeView> Hubs()
    {
        var result = new List<NodeView>();
        foreach (var id in ScopeRecord?.Hubs ?? [])
        {
            if (nodes.TryGetValue(id, out var node))
            {
                result.Add(node);
            }
        }

        return result;
    }

    /// <summary>The valid nodes allowed to hold <paramref name="role"/>.</summary>
    public IReadOnlyList<NodeView> HoldersAllowed(string role)
    {
        return Nodes().Where(n => n.Record.RolesAllowed.Contains(role)).ToList();
    }

    /// <summary>True when <paramref name="keyId"/> is a valid, unrevoked admin key.</summary>
    public bool IsAdmin(KeyId keyId) => AdminKeys.ContainsKey(keyId);

    /// <summary>
    /// True when <paramref name="keyId"/> has a valid root-signed admin record (A1, A2), revoked or not:
    /// what the root may name when it revokes an admin.
    /// </summary>
    public bool IsKnownAdmin(KeyId keyId) => KnownAdminKeys.ContainsKey(keyId);

    /// <summary>
    /// True when <paramref name="name"/> is the key id hex of a root-signed admin, revoked or not: that admin's inbox (N4).
    /// </summary>
    public bool InboxOfAdmin(string name) => KnownAdminKeys.Keys.Any(k => Convert.ToHexStringLower(k.Span) == name);

    /// <summary>The NATS users of the valid admins, sorted.</summary>
    public IReadOnlyList<string> AdminNatsUsers()
    {
        return AdminKeys.Values.Select(a => a.Record.NatsUser).Where(u => u.Length > 0).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A copy of the record of the valid, unrevoked admin with <paramref name="keyId"/> (the one A2 keeps).</summary>
    public bool TryGetAdmin(KeyId keyId, out AdminRecord record)
    {
        record = AdminKeys.TryGetValue(keyId, out var a) ? a.Record.Clone() : null!;
        return record is not null;
    }

    /// <summary>The key ids of every valid admin key, sorted.</summary>
    public IReadOnlyList<KeyId> Admins() => AdminKeys.Keys.Order().ToList();

    /// <summary>True when <paramref name="keyId"/> has a valid revocation.</summary>
    public bool IsRevoked(KeyId keyId) => RevokedKeys.ContainsKey(keyId);

    /// <summary>
    /// The valid revocation records, one per revoked key, ordered by key id. Their node_id, nats_user
    /// and mailbox are what the signer says: never drop a user or mail because of them (contracts 1.4).
    /// </summary>
    public IReadOnlyList<RevocationRecord> Revocations()
    {
        return RevokedKeys.OrderBy(p => p.Key).Select(p => p.Value).ToList();
    }

    /// <summary>
    /// True when any valid revocation names the NATS user or the mailbox. A key can have several, and
    /// <see cref="Revocations"/> shows one of them.
    /// </summary>
    public bool RevocationNames(string natsUser, string mailbox) => NamedNatsUsers.Contains(natsUser) || NamedMailboxes.Contains(mailbox);

    internal void AddNamed(RevocationRecord record)
    {
        if (record.NatsUser.Length > 0)
        {
            NamedNatsUsers.Add(record.NatsUser);
        }

        if (record.Mailbox.Length > 0)
        {
            NamedMailboxes.Add(record.Mailbox);
        }
    }

    /// <summary>The scheduler claim of a valid host. False: there is none, which counts like a claim without a role.</summary>
    public bool TryGetClaim(string hostNode, out HostClaim claim) => HostClaims.TryGetValue(hostNode, out claim!);

    /// <summary>Every host's scheduler claim, ordered by node id (ordinal).</summary>
    public IReadOnlyList<HostClaim> Claims() => HostClaims.Values.OrderBy(c => c.HostNode, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Accepts a LeaseRecord (contracts 3.3) when its scope is this roster's, its holder is a valid node,
    /// it is signed by that node's identity key and the node's roles_allowed contains the role.
    /// </summary>
    public bool TryVerifyLease(SignedRecord record, out LeaseRecord lease)
    {
        lease = null!;
        if (record.Type != RecordType.Lease)
        {
            return false;
        }

        if (!StrictUtf8.TryParse(LeaseRecord.Parser, record.Record, WireSchemas.Lease, out var parsed))
        {
            return false;
        }

        if (parsed.Scope != Scope
            || !nodes.TryGetValue(parsed.HolderNode, out var node)
            || !RosterRecords.VerifiedBy(record, node.PublicKey)
            || !node.Record.RolesAllowed.Contains(parsed.Role))
        {
            return false;
        }

        lease = parsed;
        return true;
    }

    internal void AddNode(NodeRecord record)
    {
        var key = IdentityPublicKey.Parse(record.IdentityPublicKey.Span);
        nodes[record.NodeId] = new NodeView(record.Clone(), key.KeyId, key);
        byKey[key.KeyId] = record.NodeId;
    }

    /// <summary>Keeps the newer of the record and the node's current key; on a tie the greater epoch_key_id.</summary>
    internal void OfferEpochKey(EpochKeyRecord record)
    {
        KeyId.TryFromBytes(record.EpochKeyId.Span, out var id);
        if (epochs.TryGetValue(record.NodeId, out var current)
            && (current.CreatedAtUnixMs > record.CreatedAtUnixMs
                || (current.CreatedAtUnixMs == record.CreatedAtUnixMs && current.EpochKeyId.CompareTo(id) >= 0)))
        {
            return;
        }

        epochs[record.NodeId] = new RosterEpochKey(record.NodeId, id, record.PublicKey.ToByteArray(), record.CreatedAtUnixMs);
    }
}
