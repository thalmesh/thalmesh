namespace Thalmesh.Agent.Identity;

/// <summary>
/// The verified roster of one scope, as step 3's roster library exposes it (contracts 1.5). Every answer is about
/// valid, unrevoked records of this scope only; nothing here ever reaches into another scope's roster.
/// </summary>
public interface IScopeRoster
{
    /// <summary>The scope this roster belongs to.</summary>
    string Scope { get; }

    /// <summary>This node's own id in the scope.</summary>
    string Self { get; }

    /// <summary>A valid node by id.</summary>
    RosterNode? Node(string id);

    /// <summary>
    /// Whether a counting revocation names the identity key with this id (32 lower-case hex digits). A node can be
    /// missing from the roster without it: two records conflict, or the admin that signed the node was revoked. True
    /// for text that is no key id: no node can come back with it.
    /// </summary>
    bool IsRevoked(string identityKeyId);

    /// <summary>A valid node by mailbox id.</summary>
    RosterNode? ByMailbox(string mailbox);

    /// <summary>The node's newest valid epoch key, or null when it has none.</summary>
    EpochPublicKey? CurrentEpochKey(string nodeId);

    /// <summary>The node that holds role now (its lease), or null when nobody does.</summary>
    RosterNode? RoleHolder(string role);

    /// <summary>Hub node ids in the ScopeRecord's order.</summary>
    IReadOnlyList<string> Hubs { get; }

    /// <summary>All valid nodes.</summary>
    IReadOnlyList<RosterNode> Nodes { get; }

    /// <summary>
    /// The scheduler claims, at most one per host; a host without one is not listed. Null while nobody can say whom a
    /// host follows: until the whole roster was fetched from a hub since the agent started, because a copy stored
    /// earlier can lack claims (an older agent refused them), and again while a record could not be stored.
    /// </summary>
    IReadOnlyList<RosterClaim>? Claims { get; }
}
