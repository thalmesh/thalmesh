using System.Net.Sockets;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>Probes a hub by opening (and closing) a TCP connection to its leaf port.</summary>
public sealed class TcpHubProbe(TimeSpan timeout) : IHubProbe
{
    /// <inheritdoc/>
    public async Task<bool> ReachableAsync(string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, cts.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
