using System.Net.Http.Json;
using System.Text.Json;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// Waits until the node server runs with the local clients' permissions this agent gives them. A reload is only a
/// signal: a server that refuses the new config goes on with the old one, whose permissions may be wider, and a server
/// may run another file. So the config carries a tag made from the permissions, which the server shows in /varz once
/// it has applied them. While the tag is missing, the server is asked to reload again every 30 s.
/// </summary>
public sealed class ConfigInForce(HttpClient http, NodeServerSettings settings, IServerReloader reloader, TimeProvider clock, Action<string> warn)
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(30);
    private readonly string tag = NodeConfigRenderer.PermissionsTag(settings);

    /// <summary>Completes once the permissions are in force; warns once when that takes long.</summary>
    public async Task WaitAsync(CancellationToken ct)
    {
        var since = clock.GetTimestamp();
        var warned = false;

        // Twice in a row: the first /varz of a server's life can show the new tag while a reload is still applying the
        // permissions to the clients already connected.
        var seen = 0;
        while (true)
        {
            seen = await InForceAsync(ct) ? seen + 1 : 0;
            if (seen == 2)
            {
                return;
            }

            if (seen == 0 && clock.GetElapsedTime(since) >= RetryEvery)
            {
                since = clock.GetTimestamp();
                if (!warned)
                {
                    warned = true;
                    warn("role.hold is not served: the node server does not run with this agent's config");
                }

                await ReloadAsync(ct);
            }

            await Task.Delay(CheckEvery, clock, ct);
        }
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        try
        {
            await reloader.ReloadAsync(ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            // No server to signal; asked again after the next wait.
        }
    }

    private async Task<bool> InForceAsync(CancellationToken ct)
    {
        try
        {
            var doc = await http.GetFromJsonAsync("http://" + settings.Monitor + "/varz", LeafzJsonContext.Default.VarzDoc, ct);
            return doc?.Tags?.Contains(tag, StringComparer.Ordinal) == true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
