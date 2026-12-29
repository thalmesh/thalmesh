using System.Globalization;
using System.Runtime.InteropServices;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>Reloads nats-server with SIGHUP to the pid in its pid file (macOS and Linux).</summary>
public sealed partial class SignalReloader(string pidFile) : IServerReloader
{
    private const int SigHup = 1;

    /// <inheritdoc/>
    public async Task ReloadAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("reload on Windows comes with the Windows service install");
        }

        // Read again every time: the server may have been restarted with a new pid.
        var pid = int.Parse((await File.ReadAllTextAsync(pidFile, ct)).Trim(), CultureInfo.InvariantCulture);
        if (pid <= 1)
        {
            // 0 and -1 would signal the process group or every process; 1 is init.
            throw new InvalidDataException("pid file " + pidFile + " holds " + pid);
        }

        if (Kill(pid, SigHup) != 0)
        {
            throw new IOException("reload signal failed, errno " + Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}
