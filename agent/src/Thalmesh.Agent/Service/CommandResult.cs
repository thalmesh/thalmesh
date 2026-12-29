namespace Thalmesh.Agent.Host.Service;

/// <summary>A finished command: its exit code and both output streams.</summary>
public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    /// <summary>What to show when the command failed: stderr, or stdout for tools that report errors there.</summary>
    public string Message => (Error.Trim() is { Length: > 0 } error ? error : Output.Trim()) + " (exit code " + ExitCode + ")";
}
