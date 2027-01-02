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
    private const string Ready = "Server is ready";
    private static readonly HashSet<int> HandedOut = [];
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

    /// <summary>
    /// A port nobody listens on, never the same one twice. It is below the range systems take the ports of outgoing
    /// connections from, so no client gets it before the server starts.
    /// </summary>
    public static int FreePort()
    {
        while (true)
        {
            var port = Random.Shared.Next(20_000, 32_000);
            lock (HandedOut)
            {
                if (!HandedOut.Add(port))
                {
                    continue;
                }
            }

            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                return port;
            }
            catch (SocketException)
            {
                // taken: try another
            }
        }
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
        try
        {
            await server.WaitReadyAsync(starts: 1);
            return server;
        }
        catch
        {
            server.Dispose();
            throw;
        }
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

    /// <summary>Tells the server to read its config file again (SIGHUP); it does not wait until it has.</summary>
    public void Reload() => Signal("-HUP");

    /// <summary>What the server logged so far; empty when it ended before it opened its log.</summary>
    public string Log() => File.Exists(Path.Combine(Dir, "server.log")) ? File.ReadAllText(Path.Combine(Dir, "server.log")) : string.Empty;

    /// <summary>How many config reloads the server has finished.</summary>
    public int Reloads() => Log().Split("Reloaded server configuration").Length - 1;

    /// <summary>Starts the same server again on the same port, config and store.</summary>
    public async Task RestartAsync()
    {
        Stop();
        process.Dispose();
        var before = Starts();
        (process, pid) = Launch(Dir, Conf);
        await WaitReadyAsync(before + 1);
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

    // How often a server has come up with this folder's log (a restart appends to it).
    private int Starts() => Log().Split(Ready).Length - 1;

    // Waits for this server's own word that it listens. A connect to the port would also succeed when another process
    // holds it, and the test would then talk to that one.
    private async Task WaitReadyAsync(int starts)
    {
        for (var i = 0; i < 200; i++)
        {
            if (Starts() >= starts)
            {
                return;
            }

            if (process.HasExited)
            {
                throw new InvalidOperationException("nats-server exited: " + Log());
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("nats-server did not come up: " + Log());
    }
}
