using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Thalmesh.Hub.Tests.Nats;

/// <summary>A nats-server on loopback, started from a config file and killed on dispose.</summary>
internal sealed class NatsServerProcess : IAsyncDisposable
{
    private static readonly HashSet<int> HandedOut = [];

    private readonly Process process;
    private readonly StringBuilder log = new();

    private NatsServerProcess(Process process, string configPath)
    {
        this.process = process;
        ConfigPath = configPath;
    }

    public string ConfigPath { get; }

    public int Pid => process.Id;

    public string Log
    {
        get
        {
            lock (log)
            {
                return log.ToString();
            }
        }
    }

    /// <summary>Starts nats-server -c configPath and waits until listen accepts connections.</summary>
    public static async Task<NatsServerProcess> StartAsync(string bin, string configPath, string listen)
    {
        var psi = new ProcessStartInfo(bin, ["-c", configPath])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException("nats-server did not start");
        var s = new NatsServerProcess(p, configPath);
        p.ErrorDataReceived += (_, e) => s.Append(e.Data);
        p.OutputDataReceived += (_, e) => s.Append(e.Data);
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        await WaitPortAsync(listen, s);
        return s;
    }

    /// <summary>
    /// A TCP address on 127.0.0.1 nobody listens on, as host:port, never the same one twice. The port is below the
    /// range systems take the ports of outgoing connections from, so no client gets it before the server starts.
    /// </summary>
    public static string FreeAddress()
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
                using var l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                return $"127.0.0.1:{port}";
            }
            catch (SocketException)
            {
                // taken: try another
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill();
            await process.WaitForExitAsync();
        }

        process.Dispose();
    }

    private static async Task WaitPortAsync(string listen, NatsServerProcess s)
    {
        var port = int.Parse(listen[(listen.LastIndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (s.process.HasExited)
            {
                throw new InvalidOperationException("nats-server exited:\n" + s.Log);
            }

            try
            {
                using var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(50);
            }
        }

        throw new TimeoutException($"nats-server never listened on {listen}:\n{s.Log}");
    }

    private void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (log)
        {
            log.AppendLine(line);
        }
    }
}
