namespace Thalmesh.Hub.Service;

/// <summary>Makes the running hub server re-read its config. Never restarts it.</summary>
public interface IServerReloader
{
    /// <summary>Signals the reload and returns once the signal was delivered.</summary>
    Task ReloadAsync(CancellationToken ct = default);
}
