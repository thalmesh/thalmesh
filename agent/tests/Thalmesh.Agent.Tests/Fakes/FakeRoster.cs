using Thalmesh.Agent.Identity;

namespace Thalmesh.Agent.Tests.Fakes;

/// <summary>A scope roster built by hand: nodes with mailboxes, epoch keys and role holders.</summary>
internal sealed class FakeRoster(string scope, string self) : IScopeRoster, IRosters
{
    private readonly List<RosterNode> nodes = [];
    private readonly Dictionary<string, EpochPublicKey> keys = [];
    private readonly Dictionary<string, string> holders = [];
    private readonly HashSet<string> revoked = [];

    public string Scope => scope;

    public string Self => self;

    public IReadOnlyList<string> Hubs { get; set; } = ["hub-1"];

    public IReadOnlyList<RosterNode> Nodes => nodes;

    public IReadOnlyList<RosterClaim>? Claims { get; set; }

    /// <summary>Other scopes' rosters, for multi-scope tests.</summary>
    public Dictionary<string, FakeRoster> Others { get; } = [];

    /// <summary>Adds a node with a mailbox and, unless told otherwise, a current epoch key of this scope.</summary>
    public FakeRoster With(string id, string mailbox, bool epochKey = true, params string[] roles)
    {
        nodes.Add(new RosterNode(id, mailbox, false, roles, IdentityKeyOf(scope, id)));
        if (epochKey)
        {
            keys[id] = new EpochPublicKey(scope, id, KeyIdOf(scope, id), new byte[65], 0);
        }

        return this;
    }

    /// <summary>Revokes a node's identity key, which takes the node out.</summary>
    public FakeRoster Revoked(string id)
    {
        revoked.Add(IdentityKeyOf(scope, id));
        return Without(id);
    }

    /// <summary>Takes a node out without a revocation, as a conflict of two records does.</summary>
    public FakeRoster Without(string id)
    {
        nodes.RemoveAll(n => n.Id == id);
        keys.Remove(id);
        return this;
    }

    /// <summary>Enrols a node again with another identity key.</summary>
    public FakeRoster ReEnrolled(string id, string identityKeyId)
    {
        var at = nodes.FindIndex(n => n.Id == id);
        nodes[at] = nodes[at] with { IdentityKeyId = identityKeyId };
        return this;
    }

    public FakeRoster Holding(string role, string node)
    {
        holders[role] = node;
        return this;
    }

    public FakeRoster WithKey(string node, EpochPublicKey key)
    {
        keys[node] = key;
        return this;
    }

    public IScopeRoster? For(string s) => s == scope ? this : Others.GetValueOrDefault(s);

    public RosterNode? Node(string id) => nodes.FirstOrDefault(n => n.Id == id);

    public bool IsRevoked(string identityKeyId) => revoked.Contains(identityKeyId);

    public RosterNode? ByMailbox(string mailbox) => nodes.FirstOrDefault(n => n.Mailbox == mailbox);

    public EpochPublicKey? CurrentEpochKey(string nodeId) => keys.GetValueOrDefault(nodeId);

    public RosterNode? RoleHolder(string role) => holders.TryGetValue(role, out var id) ? Node(id) : null;

    /// <summary>The identity key id of a node added with <see cref="With"/>, as hex.</summary>
    public static string IdentityKeyOf(string scope, string node) => Convert.ToHexStringLower(KeyIdOf("identity/" + scope, node));

    public static byte[] KeyIdOf(string scope, string node) =>
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(scope + "/" + node))[..16];
}
