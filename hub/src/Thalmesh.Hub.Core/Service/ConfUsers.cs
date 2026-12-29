using System.Text.RegularExpressions;

namespace Thalmesh.Hub.Service;

/// <summary>Reads the users and their permission lines out of a rendered hub config, account by account.</summary>
internal static partial class ConfUsers
{
    /// <summary>
    /// The accounts in which a user of the old config is gone or has other permissions or connection types in the
    /// new one. A reload leaves live leaf links with what they had, so those accounts' leaf links must be closed.
    /// </summary>
    public static IReadOnlySet<string> ChangedAccounts(string before, string after)
    {
        var old = Parse(before);
        var now = Parse(after);
        return old.Where(u => !now.TryGetValue(u.Key, out var p) || p != u.Value)
            .Select(u => u.Key.Account)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>True when any account changed so.</summary>
    public static bool Changed(string before, string after) => ChangedAccounts(before, after).Count > 0;

    // (account, nkey) -> the user's allow lines (permissions and connection types), in order.
    private static Dictionary<(string Account, string NKey), string> Parse(string conf)
    {
        var users = new Dictionary<(string, string), string>();
        string? account = null;
        (string, string)? current = null;
        var lines = new List<string>();
        var inAccounts = false;
        foreach (var raw in conf.Split('\n'))
        {
            var line = raw.Trim();
            inAccounts |= raw == "accounts {";
            if (inAccounts && raw == "}")
            {
                inAccounts = false;
            }

            var acc = AccountRe().Match(raw);
            var user = NKeyRe().Match(line);
            if (inAccounts && acc.Success)
            {
                Flush(users, current, lines);
                account = acc.Groups[1].Value;
                current = null;
            }
            else if (user.Success && account is not null)
            {
                Flush(users, current, lines);
                current = (account, user.Groups[1].Value);
            }
            else if (current is not null && line.StartsWith("allow", StringComparison.Ordinal))
            {
                lines.Add(line);
            }
        }

        Flush(users, current, lines);
        return users;
    }

    private static void Flush(Dictionary<(string, string), string> users, (string, string)? key, List<string> lines)
    {
        if (key is not null)
        {
            users[key.Value] = string.Join('\n', lines);
        }

        lines.Clear();
    }

    [GeneratedRegex("^  \"([^\"]+)\" \\{$")]
    private static partial Regex AccountRe();

    [GeneratedRegex("nkey: \"(U[A-Z2-7]{55})\"")]
    private static partial Regex NKeyRe();
}
