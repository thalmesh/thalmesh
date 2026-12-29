using System.Net.Http.Json;
using System.Text.Json;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>Reads /leafz from the node server's loopback monitoring port.</summary>
public sealed class MonitorLeafStatus(HttpClient http, string monitor) : ILeafStatus
{
    /// <inheritdoc/>
    public async Task<IReadOnlyList<LeafLink>> GetAsync(CancellationToken ct)
    {
        try
        {
            var doc = await http.GetFromJsonAsync("http://" + monitor + "/leafz", LeafzJsonContext.Default.LeafzDoc, ct);
            return [.. (doc?.Leafs ?? []).Select(l => new LeafLink(l.Account ?? string.Empty, l.Ip ?? string.Empty, l.Port, l.Name ?? string.Empty, l.Id, doc?.ServerId ?? string.Empty))];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return [];
        }
    }
}
