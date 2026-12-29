using System.Runtime.Versioning;

namespace Thalmesh.Agent.Host.Service;

/// <summary>Runs <c>thalmesh-agent service ...</c> on this system's service manager (macOS only for now).</summary>
public static class ServiceEntry
{
    /// <summary>Runs the arguments that follow <c>service</c>; returns the exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (!OperatingSystem.IsMacOS())
        {
            await Console.Error.WriteLineAsync("thalmesh-agent: service install is supported on macOS only for now");
            return 2;
        }

        // Before anything is read or written: as root, the files and the GUI domain would belong to the wrong user.
        if (Environment.IsPrivilegedProcess)
        {
            await Console.Error.WriteLineAsync("thalmesh-agent: do not run this as root: the services belong to the user who runs the agent");
            return 1;
        }

        var command = new ServiceCommand(LaunchdService.ForCurrentUser(), PrepareAsync, Console.Out, Console.Error);
        return await command.RunAsync(args, CancellationToken.None);
    }

    // Checks the config (the node must be paired), finds both programs, then runs render-config so the server
    // service has its config before it is loaded.
    [SupportedOSPlatform("macos")]
    private static async Task<ServiceSpec> PrepareAsync(string path, CancellationToken ct)
    {
        AgentConfig config;
        try
        {
            config = await ConfigLoader.LoadAsync(path, ct);
        }
        catch (NodeNotPairedException)
        {
            throw new ServiceException("pair this node first (thalmesh setup), then install the service");
        }

        var executable = ServiceSpec.RefuseFrameworkRun(InvokedPath.Current());
        var natsServer = NatsServerPath.Find(executable, Environment.GetEnvironmentVariable("PATH"));
        var spec = ServiceSpec.Create(executable, path, config.StateDir, natsServer, ConfigLoader.ServerConfigFile(config));
        await ConfigLoader.WriteServerConfigAsync(config, spec.ServerConfig);
        return spec;
    }
}
