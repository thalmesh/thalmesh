using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

/// <summary>Records each command as its argv (program first) and answers from a script; runs nothing.</summary>
public sealed class FakeRunner(Func<IReadOnlyList<string>, CommandResult?>? answer = null) : ICommandRunner
{
    /// <summary>Every call as program and arguments, element by element, so a space inside an argument stays visible.</summary>
    public List<string[]> Argv { get; } = [];

    public static CommandResult Exit(int code, string output = "", string error = "") => new(code, output, error);

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct)
    {
        Argv.Add([file, .. args]);
        return Task.FromResult(answer?.Invoke(args) ?? Exit(0));
    }
}
