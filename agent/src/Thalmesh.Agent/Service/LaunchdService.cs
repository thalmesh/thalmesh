using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Thalmesh.Agent.Host.Service;

/// <summary>
/// The node's services as two per-user LaunchAgents on macOS, its nats-server and the agent: plists in the user's
/// LaunchAgents folder, loaded into the GUI domain with launchctl. No root, no keychain.
/// </summary>
/// <param name="runner">Runs launchctl.</param>
/// <param name="agentsDir">The LaunchAgents folder.</param>
/// <param name="time">Clock for the waits.</param>
/// <param name="uid">The user whose GUI domain holds the jobs.</param>
/// <param name="privileged">Whether this process runs as root.</param>
[UnsupportedOSPlatform("windows")]
public sealed partial class LaunchdService(ICommandRunner runner, string agentsDir, TimeProvider time, uint uid, bool privileged) : IServiceManager
{
    private readonly Launchctl launchctl = new(runner, time, uid);

    /// <summary>The services of the current user.</summary>
    public static LaunchdService ForCurrentUser() => new(
        new ProcessRunner(),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents"),
        TimeProvider.System,
        GetUid(),
        Environment.IsPrivilegedProcess);

    /// <inheritdoc/>
    public async Task InstallAsync(ServiceSpec spec, CancellationToken ct)
    {
        RefuseRoot();
        spec.Check();

        // Rendered first, so a refused path leaves loaded services as they are. The agent goes down before its server
        // and comes up after it.
        LaunchdJob[] jobs = [LaunchdJob.Server(spec), LaunchdJob.Agent(spec)];
        var plists = jobs.Select(LaunchAgentPlist.Render).ToList();
        foreach (var job in Enumerable.Reverse(jobs))
        {
            await launchctl.UnloadAsync(job.Label, ct);
        }

        CreateLogDir(spec.LogDir);
        await LoadAsync(jobs[0].Label, plists[0], ct, " The agent is not installed; run service install again once the server loads.");
        await LoadAsync(jobs[1].Label, plists[1], ct, string.Empty);
    }

    /// <inheritdoc/>
    public async Task UninstallAsync(CancellationToken ct)
    {
        RefuseRoot();

        // The agent first, then its server. Unload before delete: when that fails the plist stays, and the job can
        // still be managed.
        foreach (var (label, _) in Enumerable.Reverse(LaunchdJob.All))
        {
            await launchctl.UnloadAsync(label, ct);
            if (File.Exists(PlistPath(label)))
            {
                File.Delete(PlistPath(label));
            }
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ServiceStatus>> StatusAsync(CancellationToken ct)
    {
        // As root the GUI domain would be gui/0, which holds neither job.
        RefuseRoot();
        var all = new List<ServiceStatus>();
        foreach (var (label, name) in Enumerable.Reverse(LaunchdJob.All))
        {
            all.Add(await StatusOfAsync(label, name, ct));
        }

        return all;
    }

    private string PlistPath(string label) => Path.Combine(agentsDir, label + ".plist");

    private async Task LoadAsync(string label, string plist, CancellationToken ct, string whatElse)
    {
        var path = PlistPath(label);
        PrivateFiles.WriteAtomic(path, plist);
        var loaded = await launchctl.BootstrapAsync(path, ct);
        if (loaded.ExitCode != 0)
        {
            throw new ServiceException(path + " is written, but launchd refused to load it: " + loaded.Message
                + ". It loads at the next login; remove it with: thalmesh-agent service uninstall." + whatElse);
        }
    }

    private async Task<ServiceStatus> StatusOfAsync(string label, string name, CancellationToken ct)
    {
        var installed = File.Exists(PlistPath(label));
        if (await launchctl.PrintAsync(label, ct) is not { } print)
        {
            return new ServiceStatus(name, installed, false, null, installed ? "installed, not loaded" : "not installed");
        }

        var job = LaunchctlPrint.Parse(print);
        var running = job.State == "running";
        var detail = (installed ? "installed, " : "loaded without a plist, ") + (job.State ?? "state unknown");
        if (!running && job.LastExitCode is { } code)
        {
            detail += ", last exit code " + code;
        }

        return new ServiceStatus(name, installed, running, job.Pid, detail);
    }

    // As root, the uid and the home folder can belong to different users.
    private void RefuseRoot()
    {
        if (privileged)
        {
            throw new ServiceException("do not run this as root: the services belong to the user who runs the agent");
        }
    }

    private static void CreateLogDir(string dir)
    {
        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(dir, Mode);
        File.SetUnixFileMode(dir, Mode);
    }

    [LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUid();
}
