using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Config;

/// <summary>
/// Writes a scope's two accounts. The scope account holds every user with generated permissions and pinned
/// connection types: nodes LEAFNODE, apps WEBSOCKET, admins STANDARD or WEBSOCKET (wss), the hub service STANDARD.
/// The hub-only account &lt;scope&gt;-hub holds ROSTER and LEASE; its only user is the hub service's state user,
/// and it has no exports, imports, leaf or WebSocket access.
/// </summary>
internal static class AccountWriter
{
    public static void WriteScope(ConfWriter c, ScopeSettings sc, RosterSnapshot roster, string domain, string systemUser)
    {
        CheckDistinctKeys(sc, roster, systemUser);
        c.Open(ConfWriter.Q(sc.Scope));
        WriteJetStream(c, sc.Limits);
        c.OpenList("users");
        c.Comment("hub service: MAIL management and the hub API");
        WriteUser(c, sc.ServiceUser, null, "STANDARD");
        foreach (var a in roster.Admins.OrderBy(a => a.KeyId, StringComparer.Ordinal))
        {
            c.Comment($"admin {a.KeyId}");
            WriteUser(c, a.NatsUser, PermissionRules.ForAdmin(sc.Scope, a), "STANDARD", "WEBSOCKET");
        }

        foreach (var n in roster.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            c.Comment($"{n.Kind} {n.Id}");
            var type = n.Kind == DeviceKind.App ? "WEBSOCKET" : "LEAFNODE";
            WriteUser(c, n.NKey, PermissionRules.ForNode(sc.Scope, domain, n), type);
        }

        // The other hubs' hub services reach this hub over wss with their peer users: hub API only.
        foreach (var n in Peers(sc, roster).OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            c.Comment($"peer hub {n.Id}");
            WriteUser(c, n.PeerNatsUser!, PermissionRules.ForPeer(sc.Scope, n.Id), "WEBSOCKET");
        }

        c.Close("]");
        c.Close("}");
    }

    public static void WriteHubOnly(ConfWriter c, ScopeSettings sc)
    {
        c.Open(ConfWriter.Q(HubConfigRenderer.HubAccount(sc.Scope)));
        c.Comment("ROSTER and LEASE; no exports, no imports, no leaf, no WebSocket");
        c.Raw("jetstream", "enabled");
        c.OpenList("users");
        WriteUser(c, sc.StateUser, null, "STANDARD");
        c.Close("]");
        c.Close("}");
    }

    /// <summary>The system account; its only user is the hub service's system user.</summary>
    public const string SystemAccount = "SYS";

    public static void WriteSystem(ConfWriter c, string systemUser)
    {
        c.Open(ConfWriter.Q(SystemAccount));
        c.Comment("hub service: closes revoked nodes' leaf links, which a reload does not");
        c.OpenList("users");
        WriteUser(c, systemUser, new Permissions(["$SYS.REQ.SERVER.*.LEAFZ", "$SYS.REQ.SERVER.*.KICK"], [SystemInboxPrefix + ".>"]), "STANDARD");
        c.Close("]");
        c.Close("}");
    }

    /// <summary>The reply prefix of the hub service's system connection.</summary>
    public const string SystemInboxPrefix = "_INBOX_hubsys";

    /// <summary>
    /// The other hubs whose peer users are rendered. A hub whose id would make its reply prefix _INBOX_&lt;id&gt; one
    /// that another user receives on (a node's mailbox, an admin's key id, the hub service's own prefixes) is left
    /// out, so a peer can never read another user's replies.
    /// </summary>
    public static IEnumerable<NodeView> Peers(ScopeSettings sc, RosterSnapshot roster)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal) { "hubsvc", "hubsys" };
        taken.UnionWith(roster.Nodes.Where(n => n.Mailbox.Length > 0).Select(n => n.Mailbox));
        taken.UnionWith(roster.Admins.Select(a => a.KeyId));
        return roster.Nodes.Where(n => n.PeerNatsUser is not null && n.Id != sc.Node && roster.Hubs.Contains(n.Id) && !taken.Contains(n.Id));
    }

    private static void CheckDistinctKeys(ScopeSettings sc, RosterSnapshot roster, string systemUser)
    {
        var keys = new HashSet<string> { sc.ServiceUser, sc.StateUser, systemUser };
        var peers = Peers(sc, roster).Select(n => n.PeerNatsUser!);
        foreach (var k in roster.Admins.Select(a => a.NatsUser).Concat(roster.Nodes.Select(n => n.NKey)).Concat(peers))
        {
            if (!keys.Add(k))
            {
                throw new InvalidDataException($"scope {sc.Scope}: nkey {k} is used by two users");
            }
        }
    }

    private static void WriteJetStream(ConfWriter c, AccountLimits l)
    {
        if (l.IsEmpty)
        {
            c.Raw("jetstream", "enabled");
            return;
        }

        c.Open("jetstream");
        if (l.MaxFile is not null)
        {
            c.Raw("max_file", l.MaxFile);
        }

        if (l.MaxMemory is not null)
        {
            c.Raw("max_mem", l.MaxMemory);
        }

        if (l.MaxStreams > 0)
        {
            c.Int("max_streams", l.MaxStreams);
        }

        if (l.MaxConsumers > 0)
        {
            c.Int("max_consumers", l.MaxConsumers);
        }

        c.Close("}");
    }

    private static void WriteUser(ConfWriter c, string nkey, Permissions? p, params string[] connectionTypes)
    {
        c.OpenItem();
        c.Str("nkey", nkey);
        c.StrList("allowed_connection_types", connectionTypes);
        if (p is not null)
        {
            c.Open("permissions");
            c.Open("publish");
            c.StrList("allow", p.Publish);
            c.Close("}");
            c.Open("subscribe");
            c.StrList("allow", p.Subscribe);
            c.Close("}");
            c.Close("}");
        }

        c.Close("}");
    }
}
