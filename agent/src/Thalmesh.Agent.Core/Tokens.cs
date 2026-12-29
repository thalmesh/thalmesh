using System.Text.RegularExpressions;

namespace Thalmesh.Agent;

/// <summary>Token rules of the contracts (node ids, lanes) that thalmesh-messaging does not generate.</summary>
public static partial class Tokens
{
    /// <summary>A node id or a lane: [a-z0-9][a-z0-9-]{0,31}.</summary>
    public static bool IsValidName(string? value) => value is not null && NameRegex().IsMatch(value);

    /// <summary>
    /// A LOCAL_IN durable: the characters of a name, up to 64, so a handler's prefix and a scope of full length fit
    /// (worker-in-&lt;scope&gt;).
    /// </summary>
    public static bool IsValidDurable(string? value) => value is not null && DurableRegex().IsMatch(value);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex DurableRegex();
}
