using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NATS.NKeys;

namespace Thalmesh.Hub.Tests.Nats;

/// <summary>
/// A malicious node server: it speaks the leaf protocol to the hub with a node's nkey and sends whatever it likes,
/// ignoring the permissions the hub announced. An honest node server would withhold such messages; the hub must
/// answer -ERR 'Permissions Violation ...' and close the link.
/// </summary>
internal sealed class RawLeafClient : IAsyncDisposable
{
    private readonly TcpClient tcp;
    private readonly NetworkStream stream;
    private readonly StreamReader reader;

    private RawLeafClient(TcpClient tcp)
    {
        this.tcp = tcp;
        stream = tcp.GetStream();
        reader = new StreamReader(stream, Encoding.ASCII);
    }

    /// <summary>Connects to the hub's leaf listener and authenticates with the node's seed.</summary>
    public static async Task<RawLeafClient> ConnectAsync(string leafAddress, TestKey key, string name)
    {
        var colon = leafAddress.LastIndexOf(':');
        var tcp = new TcpClient();
        await tcp.ConnectAsync(leafAddress[..colon], int.Parse(leafAddress[(colon + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        var c = new RawLeafClient(tcp);
        var info = await c.ReadLineAsync(TimeSpan.FromSeconds(5)) ?? throw new IOException("no INFO");
        using var doc = JsonDocument.Parse(info["INFO ".Length..]);
        var nonce = doc.RootElement.GetProperty("nonce").GetString()!;
        var sig = new byte[64];
        KeyPair.FromSeed(key.Seed).Sign(Encoding.ASCII.GetBytes(nonce), sig);
        var connect = JsonSerializer.Serialize(
            new Dictionary<string, object>
            {
                ["nkey"] = key.Public,
                ["sig"] = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_'),
                ["name"] = name,
                ["headers"] = true,
                ["compress_mode"] = "off",
            },
            RawJson.Default.DictionaryStringObject);
        await c.WriteAsync($"CONNECT {connect}\r\nPING\r\n");
        while (true)
        {
            var line = await c.ReadLineAsync(TimeSpan.FromSeconds(5)) ?? throw new IOException("closed during connect");
            if (line.StartsWith("-ERR", StringComparison.Ordinal))
            {
                throw new IOException("leaf connect refused: " + line);
            }

            if (line == "PONG")
            {
                return c;
            }
        }
    }

    /// <summary>Sends a message as if it came from the node server's side of the link.</summary>
    public Task SendAsync(string subject, string? reply, byte[] payload, string? headers = null)
    {
        var r = reply is null ? "" : reply + " ";
        if (headers is null)
        {
            return WriteAsync($"LMSG {subject} {r}{payload.Length}\r\n{Encoding.ASCII.GetString(payload)}\r\n");
        }

        var hdr = $"NATS/1.0\r\n{headers}\r\n\r\n";
        return WriteAsync($"HMSG {subject} {r}{hdr.Length} {hdr.Length + payload.Length}\r\n{hdr}{Encoding.ASCII.GetString(payload)}\r\n");
    }

    /// <summary>
    /// Reads until the hub sends -ERR or closes; returns the -ERR line (or null) and whether the link was closed.
    /// Answers the hub's pings meanwhile.
    /// </summary>
    public async Task<(string? Error, bool Closed)> ReadOutcomeAsync(TimeSpan timeout)
    {
        string? err = null;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            string? line;
            try
            {
                line = await ReadLineAsync(deadline - DateTime.UtcNow);
            }
            catch (IOException)
            {
                return (err, true);
            }
            catch (OperationCanceledException)
            {
                return (err, false);
            }

            if (line is null)
            {
                return (err, true);
            }

            if (line.StartsWith("-ERR", StringComparison.Ordinal))
            {
                err = line;
            }
            else if (line == "PING")
            {
                await WriteAsync("PONG\r\n");
            }
        }

        return (err, false);
    }

    public ValueTask DisposeAsync()
    {
        tcp.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<string?> ReadLineAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        return await reader.ReadLineAsync(cts.Token);
    }

    private async Task WriteAsync(string s)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(s));
        await stream.FlushAsync();
    }
}
