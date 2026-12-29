using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

/// <summary>
/// LaunchdService against a fake launchctl and a temp folder whose LaunchAgents folder has a space in its name:
/// nothing is loaded on this machine. Calls are compared as argv, element by element.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LaunchdServiceTests : IDisposable
{
    private const string Launchctl = "/bin/launchctl";
    private const string Agent = "com.thalmesh.agent";
    private const string Server = "com.thalmesh.nats-server";

    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-service-test-").FullName;
    private readonly InstantTime time = new();
    private readonly HashSet<string> loaded = [];
    private int bootstrapFailures;
    private bool bootoutFails;

    private string AgentsDir => Path.Combine(dir, "Launch Agents");

    private ServiceSpec Spec => new("/opt/thalmesh-agent", "/cfg/agent.json", Path.Combine(dir, "state"), "/opt/nats-server", Path.Combine(dir, "state", "server", "server.conf"));

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public async Task Install_WritesPrivatePlistsAndLogFolder_ThenBootstrapsTheServerBeforeTheAgent()
    {
        var runner = Runner();

        await Service(runner).InstallAsync(Spec, CancellationToken.None);

        Assert.Equal([Print(Agent), Print(Server), Bootstrap(Server), Bootstrap(Agent)], runner.Argv);
        Assert.Equal(LaunchAgentPlist.Render(LaunchdJob.Agent(Spec)), await File.ReadAllTextAsync(Plist(Agent)));
        Assert.Equal(LaunchAgentPlist.Render(LaunchdJob.Server(Spec)), await File.ReadAllTextAsync(Plist(Server)));
        Assert.All([Plist(Agent), Plist(Server)], p => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(p)));
        var logs = File.GetUnixFileMode(Path.Combine(dir, "state", "logs"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, logs);
    }

    [Fact]
    public async Task Reinstall_BootsOutTheAgentThenTheServer_AndWaitsBeforeBootstrap()
    {
        loaded.UnionWith([Agent, Server]);
        var runner = Runner();

        await Service(runner).InstallAsync(Spec, CancellationToken.None);

        Assert.Equal(
            [Print(Agent), Bootout(Agent), Print(Agent), Print(Server), Bootout(Server), Print(Server), Bootstrap(Server), Bootstrap(Agent)],
            runner.Argv);
    }

    [Fact]
    public async Task Bootstrap_IsRetried()
    {
        bootstrapFailures = 2;
        var runner = Runner();

        await Service(runner).InstallAsync(Spec, CancellationToken.None);

        Assert.Equal([Print(Agent), Print(Server), Bootstrap(Server), Bootstrap(Server), Bootstrap(Server), Bootstrap(Agent)], runner.Argv);
        Assert.Equal(TimeSpan.FromSeconds(1), time.Waited);
    }

    [Fact]
    public async Task AServerThatLaunchdRefuses_KeepsItsPlist_AndTheAgentIsNotLoaded()
    {
        bootstrapFailures = int.MaxValue;
        var runner = Runner();

        var error = await Assert.ThrowsAsync<ServiceException>(() => Service(runner).InstallAsync(Spec, CancellationToken.None));

        Assert.Equal(5, runner.Argv.Count(c => c.SequenceEqual(Bootstrap(Server))));
        Assert.DoesNotContain(runner.Argv, c => c.SequenceEqual(Bootstrap(Agent)));
        Assert.True(File.Exists(Plist(Server)));
        Assert.Contains("Input/output error", error.Message);
        Assert.Contains("next login", error.Message);
        Assert.Contains("service uninstall", error.Message);
        Assert.Contains("The agent is not installed", error.Message);
    }

    [Fact]
    public async Task Uninstall_WhenPrintFailsOtherwise_KeepsThePlists()
    {
        await Service(Runner()).InstallAsync(Spec, CancellationToken.None);
        var broken = new FakeRunner(_ => FakeRunner.Exit(5, error: "Input/output error"));

        await Assert.ThrowsAsync<ServiceException>(() => Service(broken).UninstallAsync(CancellationToken.None));

        Assert.True(File.Exists(Plist(Agent)));
        Assert.True(File.Exists(Plist(Server)));
    }

    [Fact]
    public async Task AsRoot_InstallUninstallAndStatus_RunNothingAndTouchNothing()
    {
        await Service(Runner()).InstallAsync(Spec, CancellationToken.None);
        File.Delete(Plist(Server));
        var runner = Runner();
        var root = Service(runner, privileged: true);

        await Assert.ThrowsAsync<ServiceException>(() => root.InstallAsync(Spec, CancellationToken.None));
        await Assert.ThrowsAsync<ServiceException>(() => root.UninstallAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ServiceException>(() => root.StatusAsync(CancellationToken.None));

        Assert.Empty(runner.Argv);
        Assert.True(File.Exists(Plist(Agent)));
        Assert.False(File.Exists(Plist(Server)));
    }

    [Fact]
    public async Task Uninstall_BootsOutTheAgentThenTheServer_RemovesBothPlists_AndCanRunTwice()
    {
        var runner = Runner();
        await Service(runner).InstallAsync(Spec, CancellationToken.None);
        runner.Argv.Clear();

        await Service(runner).UninstallAsync(CancellationToken.None);
        await Service(runner).UninstallAsync(CancellationToken.None);

        Assert.Equal(
            [Print(Agent), Bootout(Agent), Print(Agent), Print(Server), Bootout(Server), Print(Server), Print(Agent), Print(Server)],
            runner.Argv);
        Assert.False(File.Exists(Plist(Agent)));
        Assert.False(File.Exists(Plist(Server)));
        Assert.True(Directory.Exists(Path.Combine(dir, "state", "logs")));
    }

    [Fact]
    public async Task Uninstall_WhenBootoutFails_KeepsThePlist()
    {
        await Service(Runner()).InstallAsync(Spec, CancellationToken.None);
        bootoutFails = true;

        var error = await Assert.ThrowsAsync<ServiceException>(() => Service(Runner()).UninstallAsync(CancellationToken.None));

        Assert.True(File.Exists(Plist(Agent)));
        Assert.Contains("not permitted", error.Message);
        Assert.Equal(TimeSpan.FromSeconds(10), time.Waited);
    }

    [Fact]
    public async Task Status_ReportsBothJobs_NotInstalled_NotLoaded_Running_AndExited()
    {
        var output = "x = {\n\tstate = running\n\tpid = 42\n\tendpoints = {\n\t\tstate = active\n\t}\n}\n";
        var runner = new FakeRunner(args => loaded.Contains(args[1].Split('/')[^1]) ? FakeRunner.Exit(0, output) : FakeRunner.Exit(113));
        var service = Service(runner);
        Assert.Equal([Status("agent", "not installed"), Status("nats-server", "not installed")], await service.StatusAsync(CancellationToken.None));

        Directory.CreateDirectory(AgentsDir);
        await File.WriteAllTextAsync(Plist(Agent), "x");
        await File.WriteAllTextAsync(Plist(Server), "x");
        loaded.Add(Server);
        var serverUp = new ServiceStatus("nats-server", true, true, 42, "installed, running");
        Assert.Equal([new ServiceStatus("agent", true, false, null, "installed, not loaded"), serverUp], await service.StatusAsync(CancellationToken.None));

        loaded.Add(Agent);
        output = "\tstate = spawn scheduled\n\tlast exit code = 3\n";
        var exited = new ServiceStatus("agent", true, false, null, "installed, spawn scheduled, last exit code 3");
        Assert.Equal(exited, (await service.StatusAsync(CancellationToken.None))[0]);
        Assert.All(runner.Argv, call => Assert.Equal("print", call[1]));
    }

    private static ServiceStatus Status(string name, string detail) => new(name, false, false, null, detail);

    private static string[] Print(string label) => [Launchctl, "print", "gui/501/" + label];

    private static string[] Bootout(string label) => [Launchctl, "bootout", "gui/501/" + label];

    private string[] Bootstrap(string label) => [Launchctl, "bootstrap", "gui/501", Plist(label)];

    private string Plist(string label) => Path.Combine(AgentsDir, label + ".plist");

    private LaunchdService Service(FakeRunner runner, bool privileged = false) => new(runner, AgentsDir, time, 501, privileged);

    // A small launchd: each job is loaded or not.
    private FakeRunner Runner() => new(args =>
    {
        switch (args[0])
        {
            case "print":
                return FakeRunner.Exit(loaded.Contains(args[1].Split('/')[^1]) ? 0 : 113);
            case "bootout" when bootoutFails:
                return FakeRunner.Exit(1, error: "Operation not permitted");
            case "bootout":
                loaded.Remove(args[1].Split('/')[^1]);
                return FakeRunner.Exit(0);
            default:
                if (bootstrapFailures-- > 0)
                {
                    return FakeRunner.Exit(5, error: "Input/output error");
                }

                loaded.Add(Path.GetFileNameWithoutExtension(args[2]));
                return FakeRunner.Exit(0);
        }
    });
}
