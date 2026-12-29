using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NATS.NKeys;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// A bare NATS protocol client for permission tests: it authenticates with an nkey, sends one PUB or SUB, then PING,
/// and returns the -ERR lines the server sent before the PONG. A denied operation answers
/// "Permissions Violation for Publish to ..." or "... for Subscription to ...", and the connection stays open.
/// </summary>
internal sealed class RawNatsClient : IAsyncDisposable
{
    private readonly TcpClient tcp;
    private readonly StreamReader reader;
    private readonly Stream stream;
    private int sid;

    private RawNatsClient(TcpClient tcp)
    {
        this.tcp = tcp;
        stream = tcp.GetStream();
        reader = new StreamReader(stream, Encoding.ASCII);
    }

    public static async Task<RawNatsClient> ConnectAsync(int port, (string Seed, string Public) user)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var client = new RawNatsClient(tcp);
        var info = (await client.reader.ReadLineAsync())!;
        var nonce = JsonDocument.Parse(info[5..]).RootElement.GetProperty("nonce").GetString()!;
        using var pair = KeyPair.FromSeed(user.Seed);
        var signature = new byte[64];
        pair.Sign(Encoding.ASCII.GetBytes(nonce), signature);
        var sig = Convert.ToBase64String(signature).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        await client.SendAsync($"CONNECT {{\"nkey\":\"{user.Public}\",\"sig\":\"{sig}\",\"verbose\":false,\"pedantic\":false,\"protocol\":1}}\r\n");
        var errors = await client.PingAsync();
        return errors.Count == 0 ? client : throw new InvalidOperationException("connect refused: " + string.Join("; ", errors));
    }

    /// <summary>The server's errors for a publish to subject.</summary>
    public async Task<List<string>> PublishAsync(string subject)
    {
        await SendAsync($"PUB {subject} 0\r\n\r\n");
        return await PingAsync();
    }

    /// <summary>The server's errors for a subscription to subject.</summary>
    public async Task<List<string>> SubscribeAsync(string subject)
    {
        await SendAsync($"SUB {subject} {++sid}\r\n");
        return await PingAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await stream.DisposeAsync();
        tcp.Dispose();
    }

    private async Task SendAsync(string text)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text));
        await stream.FlushAsync();
    }

    private async Task<List<string>> PingAsync()
    {
        await SendAsync("PING\r\n");
        var errors = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("connection closed");
            if (line == "PONG")
            {
                return errors;
            }

            if (line.StartsWith("-ERR", StringComparison.Ordinal))
            {
                errors.Add(line);
            }
        }
    }
}
