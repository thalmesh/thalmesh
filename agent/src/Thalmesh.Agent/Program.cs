using System.Runtime.InteropServices;
using Thalmesh.Agent.Host;
using Thalmesh.Agent.Host.Service;

// thalmesh-agent render-config <config.json> [<out>]   writes the node server config (mode 0600)
// thalmesh-agent run <config.json>                     runs the agent until SIGINT or SIGTERM
// thalmesh-agent service install|uninstall|status      the agent and its node server as services (macOS)
if (args is ["service", .. var serviceArgs])
{
    return await ServiceEntry.RunAsync(serviceArgs);
}

if (args.Length < 2 || args[0] is not ("render-config" or "run"))
{
    await Console.Error.WriteLineAsync("usage: thalmesh-agent render-config <config.json> [<out>] | run <config.json> | service install <config.json>|uninstall|status");
    return 64;
}

if (OperatingSystem.IsWindows())
{
    await Console.Error.WriteLineAsync("thalmesh-agent: not supported on Windows yet (key files and reload).");
    return 2;
}

var config = await ConfigLoader.LoadAsync(args[1]);
if (args[0] == "render-config")
{
    Console.WriteLine(await ConfigLoader.WriteServerConfigAsync(config, args.Length > 2 ? args[2] : null));
    return 0;
}

ConfigLoader.EnsureLocalSeeds(config);

using var stop = new CancellationTokenSource();
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
return await AgentHost.RunAsync(config, stop.Token);

void Stop(PosixSignalContext context)
{
    context.Cancel = true;
    stop.Cancel();
}
