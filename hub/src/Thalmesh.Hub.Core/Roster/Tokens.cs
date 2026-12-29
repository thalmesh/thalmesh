using System.Text.RegularExpressions;

namespace Thalmesh.Hub.Roster;

/// <summary>Token rules of the subject scheme and the roster.</summary>
public static partial class Tokens
{
    /// <summary>The scope id the LOCAL account takes.</summary>
    public const string ReservedScope = "local";

    /// <summary>A well-formed, unreserved scope id.</summary>
    public static bool IsScope(string? s) => s is not null && TokenRe().IsMatch(s) && s != ReservedScope;

    /// <summary>A well-formed node id or role.</summary>
    public static bool IsToken(string? s) => s is not null && TokenRe().IsMatch(s);

    /// <summary>A key id: 16 bytes as lowercase hex.</summary>
    public static bool IsKeyId(string? s) => s is not null && KeyIdRe().IsMatch(s);

    /// <summary>A NATS user as the roster rules see it: ^U[A-Z2-7]{55}$ (the renderer also checks the nkey checksum).</summary>
    public static bool IsNatsUser(string? s) => s is not null && NatsUserRe().IsMatch(s);

    /// <summary>A well-formed mailbox id.</summary>
    public static bool IsMailbox(string? s) => s is not null && MailboxRe().IsMatch(s);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,31}\z")]
    private static partial Regex TokenRe();

    [GeneratedRegex(@"^[a-z0-9]{12,40}\z")]
    private static partial Regex MailboxRe();

    [GeneratedRegex(@"^U[A-Z2-7]{55}\z")]
    private static partial Regex NatsUserRe();

    [GeneratedRegex(@"^[0-9a-f]{32}\z")]
    private static partial Regex KeyIdRe();
}
