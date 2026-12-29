using System.ComponentModel;
using System.Diagnostics;

namespace Thalmesh.Agent.Host.Service;

/// <summary>Runs commands as child processes, with an argument list and no shell.</summary>
public sealed class ProcessRunner : ICommandRunner
{
    /// <inheritdoc/>
    public async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Start(start);
        try
        {
            // Both streams at once: a child that fills one pipe would otherwise never exit.
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return new CommandResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }
    }

    private static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw new ServiceException("could not start " + start.FileName);
        }
        catch (Win32Exception e)
        {
            throw new ServiceException("could not start " + start.FileName + ": " + e.Message);
        }
    }
}
