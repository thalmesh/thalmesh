using System.Net.Http.Json;
using System.Text.Json;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// Waits until the node server runs the config this agent wrote. A reload is only a signal: a server that refuses the
/// new config goes on with the old one, whose permissions may be wider. The server's /varz says when it last loaded
/// its config; that has to be after writtenAt, the time of the agent's write.
/// </summary>
public sealed class ConfigInForce(HttpClient http, string monitor, Func<DateTimeOffset?> writtenAt, TimeProvider clock, Action<string> warn)
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan WarnAfter = TimeSpan.FromSeconds(30);

    /// <summary>Completes once the config is in force; warns once when that takes long.</summary>
    public async Task WaitAsync(CancellationToken ct)
    {
        var started = clock.GetTimestamp();
        var warned = false;
        while (!await LoadedAsync(ct))
        {
            if (!warned && clock.GetElapsedTime(started) >= WarnAfter)
            {
                warned = true;
                warn("role.hold is not served: the node server has not loaded the agent's config");
            }

            await Task.Delay(CheckEvery, clock, ct);
        }
    }

    private async Task<bool> LoadedAsync(CancellationToken ct)
    {
        if (writtenAt() is not { } written)
        {
            return false;
        }

        try
        {
            var doc = await http.GetFromJsonAsync("http://" + monitor + "/varz", LeafzJsonContext.Default.VarzDoc, ct);
            return doc is not null && doc.ConfigLoadTime > written;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
