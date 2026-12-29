namespace Thalmesh.Agent.Receive;

/// <summary>A parsed mailbox subject: "{scope}.node.{mailbox}.in" or "{scope}.role.{role}.in".</summary>
public sealed record MailSubject(string Scope, string? Mailbox, string? Role)
{
    /// <summary>Parses a mailbox subject, or returns null.</summary>
    public static MailSubject? Parse(string subject)
    {
        var parts = subject.Split('.');
        if (parts.Length != 4 || parts[3] != "in")
        {
            return null;
        }

        return parts[1] switch
        {
            "node" => new MailSubject(parts[0], parts[2], null),
            "role" => new MailSubject(parts[0], null, parts[2]),
            _ => null,
        };
    }
}
