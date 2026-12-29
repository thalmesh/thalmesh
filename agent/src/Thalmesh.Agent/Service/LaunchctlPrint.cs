using System.Globalization;

namespace Thalmesh.Agent.Host.Service;

/// <summary>
/// The few lines of <c>launchctl print</c> the status shows. Its output is not a stable format, so anything missing is
/// simply unknown.
/// </summary>
public sealed record LaunchctlPrint(string? State, int? Pid, int? LastExitCode)
{
    /// <summary>Takes the first <c>state</c>, <c>pid</c> and <c>last exit code</c> lines.</summary>
    public static LaunchctlPrint Parse(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries);
        return new LaunchctlPrint(Value(lines, "state"), Number(Value(lines, "pid")), Number(Value(lines, "last exit code")));
    }

    private static string? Value(string[] lines, string key) =>
        lines.FirstOrDefault(l => l.StartsWith(key + " = ", StringComparison.Ordinal))?[(key.Length + 3)..];

    private static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
}
