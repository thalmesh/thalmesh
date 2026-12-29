namespace Thalmesh.Hub.Service;

/// <summary>When the running hub server last loaded its config, so a reload is known to have taken effect.</summary>
public interface IConfigLoadTime
{
    /// <summary>The server's config_load_time.</summary>
    Task<DateTimeOffset> GetAsync(CancellationToken ct = default);
}
