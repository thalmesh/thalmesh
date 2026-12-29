using System.Text.Json;

namespace Thalmesh.Hub.Service;

/// <summary>
/// Reads config_load_time from the hub server's loopback monitor (/varz). The system user may only list and kick
/// leaf links, so the monitor listener, which the settings keep on loopback, is the way to see a reload land.
/// </summary>
public sealed class MonitorConfigLoadTime : IConfigLoadTime, IDisposable
{
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly Uri varz;

    /// <summary>Creates a reader for the monitor at host:port.</summary>
    public MonitorConfigLoadTime(string monitor)
    {
        varz = new Uri($"http://{monitor}/varz");
    }

    /// <inheritdoc />
    public async Task<DateTimeOffset> GetAsync(CancellationToken ct = default)
    {
        await using var body = await http.GetStreamAsync(varz, ct);
        using var doc = await JsonDocument.ParseAsync(body, cancellationToken: ct);
        return doc.RootElement.GetProperty("config_load_time").GetDateTimeOffset();
    }

    /// <inheritdoc />
    public void Dispose() => http.Dispose();
}
