using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// One nats-server from the repo's .tools/bin, on loopback only, with its config and store in a temp folder.
/// The tests fail (never skip) when the binary is missing: run agent/scripts/fetch-tools.sh.
/// </summary>
internal sealed class NatsServerProcess : IDisposable
{
    private Process process;
    private string pid;
    private bool suspended;

    private NatsServerProcess(string dir, int port, string conf)
    {
        (process, pid) = Launch(dir, conf);
        Dir = dir;
        Port = port;
        Conf = conf;
    }

    public string Conf { get; }

    public string Dir { get; }

    public int Port { get; }

    public string Url => $"nats://127.0.0.1:{Port}";

    public static string Binary
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, ".tools", "bin", "nats-server")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            return dir is null
                ? throw new FileNotFoundException("nats-server not found; run agent/scripts/fetch-tools.sh")
                : Path.Combine(dir, ".tools", "bin", "nats-server");
        }
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>A fresh temp folder for a server.</summary>
    public static string NewDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "thalmesh-agent-test", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Starts a server whose config is built from its folder and client port, and waits until it listens.</summary>
    public static async Task<NatsServerProcess> StartAsync(string name, Func<string, int, string> config)
    {
        var dir = NewDir(name);
        var port = FreePort();
        var conf = Path.Combine(dir, "server.conf");
        await File.WriteAllTextAsync(conf, config(dir, port));
        return await StartFileAsync(dir, port, conf);
    }

    /// <summary>Starts a server from a config file already written, listening on port.</summary>
    public static async Task<NatsServerProcess> StartFileAsync(string dir, int port, string conf)
    {
        var server = new NatsServerProcess(dir, port, conf);
        await server.WaitListeningAsync();
        return server;
    }

    /// <summary>Kills the server (kill -9) and keeps its folder.</summary>
    public void Stop()
    {
        if (!process.HasExited)
        {
            Signal("-KILL");
            process.WaitForExit(5000);
        }
    }

    /// <summary>Freezes the server (SIGSTOP), as sleep does: its sockets stay open and nothing answers.</summary>
    public void Suspend()
    {
        Signal("-STOP");
        suspended = true;
    }

    /// <summary>Lets a frozen server go on (SIGCONT).</summary>
    public void Resume()
    {
        if (suspended)
        {
            suspended = false;
            Signal("-CONT");
        }
    }

    /// <summary>What the server logged so far.</summary>
    public string Log() => File.ReadAllText(Path.Combine(Dir, "server.log"));

    /// <summary>Starts the same server again on the same port, config and store.</summary>
    public async Task RestartAsync()
    {
        Stop();
        process.Dispose();
        (process, pid) = Launch(Dir, Conf);
        await WaitListeningAsync();
    }

    public void Dispose()
    {
        Stop();
        process.Dispose();
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
            // left for the OS temp cleanup
        }
    }

    private void Signal(string signal)
    {
        using var kill = Process.Start("/bin/kill", [signal, pid]);
        kill.WaitForExit();
    }

    // Through a shell, which prints the server's pid: the test host spins in its child handling while a child of its
    // own is frozen, so the server must not be one.
    private static (Process Shell, string Pid) Launch(string dir, string conf)
    {
        var start = new ProcessStartInfo("/bin/sh", ["-c", "\"$0\" \"$@\" & echo $!; exec 2>/dev/null; wait", Binary, "-c", conf, "-l", Path.Combine(dir, "server.log")])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        var shell = Process.Start(start) ?? throw new InvalidOperationException("nats-server did not start");
        return (shell, shell.StandardOutput.ReadLine() ?? throw new InvalidOperationException("nats-server did not start"));
    }

    private async Task WaitListeningAsync()
    {
        for (var i = 0; i < 100; i++)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException("nats-server exited: " + await File.ReadAllTextAsync(Path.Combine(Dir, "server.log")));
            }

            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, Port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException("nats-server did not listen");
    }
}
