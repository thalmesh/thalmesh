using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Config;

/// <summary>
/// Builds the generated permissions of node, app and admin users. Nobody but the hub service gets a $KV subject or a
/// DIRECT.GET or STREAM API: ROSTER and LEASE live in the hub-only account and are reached through the hub API.
/// </summary>
public static class PermissionRules
{
    /// <summary>
    /// A node's or an app's user may publish to any node's or role's mailbox of the scope; pull, inspect and ack its
    /// own mailbox consumer and the consumers of the roles it may hold; send hub API requests; and receive on its own
    /// inbox prefix and the roster watch subject. Every JetStream API subject is granted as $JS.API (apps) and under
    /// the hub's domain (nodes, whose calls cross the leaf in that form), with the same exact names.
    /// </summary>
    public static Permissions ForNode(string scope, string domain, NodeView n)
    {
        var pub = new List<string> { $"{scope}.node.*.in", $"{scope}.role.*.in" };
        pub.AddRange(ConsumerApi(domain, MailNames.MailboxConsumer(n.Mailbox)));
        foreach (var r in n.Roles)
        {
            pub.AddRange(ConsumerApi(domain, MailNames.RoleConsumer(r)));
        }

        pub.AddRange(HubApi.Requests(scope));
        return new Permissions(pub, [MailNames.InboxPrefix(n.Mailbox) + ".>", HubApi.RosterWatch(scope)]);
    }

    /// <summary>An admin may send hub API requests and receive on its own reply prefix, nothing else.</summary>
    public static Permissions ForAdmin(string scope, AdminView a) =>
        new(HubApi.Requests(scope), [AdminInboxPrefix(a) + ".>"]);

    /// <summary>Another hub's hub service: the hub API requests and its own _INBOX_&lt;hub node id&gt; prefix.</summary>
    public static Permissions ForPeer(string scope, string hubNode) =>
        new(HubApi.Requests(scope), ["_INBOX_" + hubNode + ".>"]);

    /// <summary>The reply prefix of an admin's connections.</summary>
    public static string AdminInboxPrefix(AdminView a) => "_INBOX_" + a.KeyId;

    private static IEnumerable<string> ConsumerApi(string domain, string consumer)
    {
        foreach (var api in new[] { "$JS.API", $"$JS.{domain}.API" })
        {
            yield return $"{api}.CONSUMER.MSG.NEXT.{MailNames.Stream}.{consumer}";
            yield return $"{api}.CONSUMER.INFO.{MailNames.Stream}.{consumer}";
        }

        yield return $"$JS.ACK.{MailNames.Stream}.{consumer}.>";
    }
}
