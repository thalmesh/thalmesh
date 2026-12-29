using System.Text.Json;

namespace Thalmesh.Agent.Host.Service;

/// <summary>
/// <c>thalmesh-agent service install|uninstall|status</c>: runs one verb on a service manager and turns the result
/// into text and an exit code (0 done or running, 1 failed, 3 not installed or not running, 64 usage).
/// </summary>
/// <param name="manager">This system's service manager.</param>
/// <param name="prepare">
/// Reads and checks a config file, writes the node server config (render-config) and says what the services run.
/// </param>
/// <param name="output">Where results go.</param>
/// <param name="error">Where errors go.</param>
public sealed class ServiceCommand(
    IServiceManager manager,
    Func<string, CancellationToken, Task<ServiceSpec>> prepare,
    TextWriter output,
    TextWriter error)
{
    /// <summary>The usage line.</summary>
    public const string Usage = "usage: thalmesh-agent service install <config.json> | uninstall | status";

    /// <summary>Runs the arguments that follow <c>service</c>; returns the exit code.</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        try
        {
            switch (args)
            {
                case ["install", var config]:
                    return await InstallAsync(config, ct);
                case ["uninstall"]:
                    await manager.UninstallAsync(ct);
                    await output.WriteLineAsync("services uninstalled (agent, nats-server)");
                    return 0;
                case ["status"]:
                    return await StatusAsync(ct);
                default:
                    await error.WriteLineAsync(Usage);
                    return 64;
            }
        }
        catch (Exception e) when (e is ServiceException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync("thalmesh-agent: " + e.Message);
            return 1;
        }
    }

    private async Task<int> InstallAsync(string config, CancellationToken ct)
    {
        await manager.InstallAsync(await prepare(config, ct), ct);
        await output.WriteLineAsync("services installed and started (nats-server, agent)");
        return 0;
    }

    private async Task<int> StatusAsync(CancellationToken ct)
    {
        var all = await manager.StatusAsync(ct);
        foreach (var status in all)
        {
            var pid = status.Pid is { } id ? ", pid " + id : string.Empty;
            await output.WriteLineAsync(status.Name + ": " + status.Detail + pid);
        }

        return all.All(s => s is { Installed: true, Running: true }) ? 0 : 3;
    }
}
