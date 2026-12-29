using System.Diagnostics;

namespace Thalmesh.Hub.Service;

/// <summary>Reloads with `nats-server --signal reload=&lt;pid&gt;`, the pid read fresh each time.</summary>
public sealed class SignalReloader : IServerReloader
{
    private readonly string natsServer;
    private readonly Func<int> pid;

    /// <summary>Creates a reloader for the server binary and a function that gives the running server's pid.</summary>
    public SignalReloader(string natsServer, Func<int> pid)
    {
        this.natsServer = natsServer;
        this.pid = pid;
    }

    /// <summary>A reloader that reads the pid from the server's pid file.</summary>
    public static SignalReloader FromPidFile(string natsServer, string pidFile) =>
        new(natsServer, () => int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture));

    /// <inheritdoc />
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        var target = pid();
        using (var p = Process.GetProcessById(target))
        {
            if (p.ProcessName != "nats-server")
            {
                throw new InvalidOperationException($"pid {target} is {p.ProcessName}, not nats-server");
            }
        }

        var psi = new ProcessStartInfo(natsServer, ["--signal", $"reload={target}"])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var signal = Process.Start(psi) ?? throw new InvalidOperationException("could not run nats-server --signal");
        var stdout = signal.StandardOutput.ReadToEndAsync(ct);
        var stderr = signal.StandardError.ReadToEndAsync(ct);
        await signal.WaitForExitAsync(ct);
        await stdout;
        var err = await stderr;
        if (signal.ExitCode != 0)
        {
            throw new InvalidOperationException($"nats-server --signal reload failed ({signal.ExitCode}): {err}");
        }
    }
}
