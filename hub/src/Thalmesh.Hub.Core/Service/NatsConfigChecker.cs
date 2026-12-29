using System.Diagnostics;

namespace Thalmesh.Hub.Service;

/// <summary>
/// `nats-server -t -c &lt;file&gt;`. A refused reload leaves the old config running while the signal still exits 0,
/// so the hub checks first and never records a config the server would refuse.
/// </summary>
public sealed class NatsConfigChecker : IConfigChecker
{
    private readonly string natsServer;

    /// <summary>Creates a checker for the nats-server binary.</summary>
    public NatsConfigChecker(string natsServer)
    {
        this.natsServer = natsServer;
    }

    /// <inheritdoc />
    public async Task CheckAsync(string path, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(natsServer, ["-t", "-c", path]) { RedirectStandardError = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not run nats-server -t");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        var output = await stdout + await stderr;
        if (p.ExitCode != 0)
        {
            throw new InvalidDataException($"nats-server refuses the new config: {output.Trim()}");
        }
    }
}
