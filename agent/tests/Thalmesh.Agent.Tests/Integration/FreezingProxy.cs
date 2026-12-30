using System.Net;
using System.Net.Sockets;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// A TCP proxy to a server on loopback that freezes at the nth piece of traffic from the client (a read, over all its
/// connections): that and everything after it, both ways, stays undelivered while the connections stay open. So
/// whatever the client waits for then never comes.
/// </summary>
internal sealed class FreezingProxy : IDisposable
{
    private readonly TcpListener listener;
    private readonly int serverPort;
    private readonly int freezeAt;
    private readonly Action frozen;
    private readonly CancellationTokenSource closed = new();
    private int pieces;

    public FreezingProxy(int serverPort, int freezeAt, Action frozen)
    {
        listener = new TcpListener(IPAddress.Loopback, 0);
        this.serverPort = serverPort;
        this.freezeAt = freezeAt;
        this.frozen = frozen;
        listener.Start();
        _ = AcceptAsync();
    }

    /// <summary>The port it listens on. The system picks it at the bind, so nothing else can take it first.</summary>
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public void Dispose()
    {
        closed.Cancel();
        listener.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = ServeAsync(await listener.AcceptTcpClientAsync(closed.Token));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // closed
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var server = new TcpClient();
        using (client)
        {
            try
            {
                await server.ConnectAsync(IPAddress.Loopback, serverPort, closed.Token);
                var up = PumpAsync(client.GetStream(), server.GetStream(), Count);
                var down = PumpAsync(server.GetStream(), client.GetStream(), () => { });
                await Task.WhenAny(up, down);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException)
            {
                // closed
            }
        }
    }

    private void Count()
    {
        if (Interlocked.Increment(ref pieces) == freezeAt)
        {
            frozen();
        }
    }

    private async Task PumpAsync(NetworkStream from, NetworkStream to, Action read)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (await from.ReadAsync(buffer, closed.Token) is var n && n > 0)
            {
                read();
                if (Volatile.Read(ref pieces) >= freezeAt)
                {
                    await Task.Delay(Timeout.Infinite, closed.Token);
                }

                await to.WriteAsync(buffer.AsMemory(0, n), closed.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // closed
        }
    }
}
