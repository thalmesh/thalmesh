namespace Thalmesh.Hub.Roster;

/// <summary>
/// One scope's valid roster at one moment, as the hub needs it. The identity library verifies the signed records and
/// hands over only valid, unrevoked nodes (its Roster.Node and Roster.Hubs); a revoked node is simply absent here.
/// </summary>
public sealed record RosterSnapshot
{
    /// <summary>The scope id; it names the scope's NATS account.</summary>
    public required string Scope { get; init; }

    /// <summary>The valid, unrevoked NodeRecords of the scope.</summary>
    public IReadOnlyList<NodeView> Nodes { get => field ?? []; init; } = [];

    /// <summary>The valid admins of the scope that have a NATS user.</summary>
    public IReadOnlyList<AdminView> Admins { get => field ?? []; init; } = [];

    /// <summary>
    /// Mailboxes whose queued mail is dropped (contract 1.8): of nodes whose latest stored NodeRecord's identity key
    /// has a counting revocation, mapped to "node.key id hex", so a drop is remembered per node and key.
    /// </summary>
    public IReadOnlyDictionary<string, string> RevokedMail { get => field ?? new Dictionary<string, string>(); init; } = new Dictionary<string, string>();

    /// <summary>Node ids of the scope's hubs, most preferred first (ScopeRecord order).</summary>
    public IReadOnlyList<string> Hubs { get => field ?? []; init; } = [];

    /// <summary>The valid node with the given id, or null.</summary>
    public NodeView? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>The position of a node among the hubs that are valid nodes, or -1.</summary>
    public int HubIndex(string node)
    {
        var i = 0;
        foreach (var h in Hubs)
        {
            if (Node(h) is null)
            {
                continue;
            }

            if (h == node)
            {
                return i;
            }

            i++;
        }

        return -1;
    }
}
