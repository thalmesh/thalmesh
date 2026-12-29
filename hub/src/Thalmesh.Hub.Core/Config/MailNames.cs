namespace Thalmesh.Hub.Config;

/// <summary>Names of the hub's mail stream, its consumers and the per-node reply prefix.</summary>
public static class MailNames
{
    /// <summary>The hub's mail stream.</summary>
    public const string Stream = "MAIL";

    /// <summary>The durable consumer of a node's mailbox.</summary>
    public static string MailboxConsumer(string mailbox) => "mb-" + mailbox;

    /// <summary>The durable consumer of a role's mailbox.</summary>
    public static string RoleConsumer(string role) => "role-" + role;

    /// <summary>The reply prefix every connection of a node must use.</summary>
    public static string InboxPrefix(string mailbox) => "_INBOX_" + mailbox;

    /// <summary>The subject of a node's mailbox.</summary>
    public static string MailboxSubject(string scope, string mailbox) => $"{scope}.node.{mailbox}.in";

    /// <summary>The subject of a role's mailbox.</summary>
    public static string RoleSubject(string scope, string role) => $"{scope}.role.{role}.in";
}
