namespace Thalmesh.Agent.Host.Service;

/// <summary>Runs a system command (launchctl) and returns what it said.</summary>
public interface ICommandRunner
{
    /// <summary>Runs file with these arguments (no shell) until it exits.</summary>
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct);
}
