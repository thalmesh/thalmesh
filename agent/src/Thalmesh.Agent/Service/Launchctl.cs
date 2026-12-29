namespace Thalmesh.Agent.Host.Service;

/// <summary>The launchctl calls on one of the node's jobs, by label, in the user's GUI domain.</summary>
public sealed class Launchctl(ICommandRunner runner, TimeProvider time, uint uid)
{
    /// <summary>The system's launchctl.</summary>
    public const string Binary = "/bin/launchctl";

    private const int NoSuchDomain = 112;
    private const int NoSuchService = 113;
    private const int UnloadPolls = 50;
    private const int BootstrapTries = 5;

    private static readonly TimeSpan UnloadPoll = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan BootstrapWait = TimeSpan.FromMilliseconds(500);

    private string Domain => "gui/" + uid;

    private string Target(string label) => Domain + "/" + label;

    /// <summary>
    /// <c>launchctl print</c> of the job, or null when launchd does not know the job or the user has no GUI session.
    /// Throws on any other failure: it does not say whether the job is loaded.
    /// </summary>
    public async Task<string?> PrintAsync(string label, CancellationToken ct)
    {
        var result = await runner.RunAsync(Binary, ["print", Target(label)], ct);
        return result.ExitCode switch
        {
            0 => result.Output,
            NoSuchDomain or NoSuchService => null,
            _ => throw new ServiceException("launchctl print failed: " + result.Message),
        };
    }

    /// <summary>
    /// Unloads the job when it is loaded and waits (about 10 s at most) until launchd no longer knows it. Throws when it
    /// stays loaded.
    /// </summary>
    public async Task UnloadAsync(string label, CancellationToken ct)
    {
        if (await PrintAsync(label, ct) is null)
        {
            return;
        }

        // bootout may report "in progress" while the job is still going away, so print decides.
        var bootout = await runner.RunAsync(Binary, ["bootout", Target(label)], ct);
        for (var poll = 0; poll < UnloadPolls; poll++)
        {
            if (await PrintAsync(label, ct) is null)
            {
                return;
            }

            await Task.Delay(UnloadPoll, time, ct);
        }

        throw new ServiceException("launchd did not unload " + Target(label) + ": " + bootout.Message);
    }

    /// <summary>Loads the plist. Right after a bootout this can fail for a moment, so it is tried a few times.</summary>
    public async Task<CommandResult> BootstrapAsync(string plist, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await runner.RunAsync(Binary, ["bootstrap", Domain, plist], ct);
            if (result.ExitCode == 0 || attempt == BootstrapTries)
            {
                return result;
            }

            await Task.Delay(BootstrapWait, time, ct);
        }
    }
}
