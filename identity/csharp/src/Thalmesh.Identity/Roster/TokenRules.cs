namespace Thalmesh.Identity.Roster;

/// <summary>Token rules of contracts 1.1, written out without a regex engine.</summary>
public static class TokenRules
{
    /// <summary>True when <paramref name="s"/> is a scope id; "local" is reserved.</summary>
    public static bool IsValidScope(string s) => IsToken(s) && s != "local";

    /// <summary>True when <paramref name="s"/> is a node id: [a-z0-9][a-z0-9-]{0,31}.</summary>
    public static bool IsValidNodeId(string s) => IsToken(s);

    /// <summary>True when <paramref name="s"/> is a role token: [a-z0-9][a-z0-9-]{0,31}.</summary>
    public static bool IsValidRole(string s) => IsToken(s);

    /// <summary>True when <paramref name="s"/> is a mailbox id: [a-z0-9]{12,40}.</summary>
    public static bool IsValidMailbox(string s)
    {
        return s.Length is >= 12 and <= 40 && s.All(IsLowerAlnum);
    }

    /// <summary>
    /// True when <paramref name="s"/> has the shape of a NATS user public nkey: U followed by 55 base32
    /// characters. The checksum is the server's to check.
    /// </summary>
    public static bool IsValidNatsUser(string s)
    {
        return s.Length == 56 && s[0] == 'U' && s.Skip(1).All(c => c is >= 'A' and <= 'Z' or >= '2' and <= '7');
    }

    private static bool IsToken(string s)
    {
        return s.Length is >= 1 and <= 32 && IsLowerAlnum(s[0]) && s.All(c => IsLowerAlnum(c) || c == '-');
    }

    private static bool IsLowerAlnum(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9';
}
