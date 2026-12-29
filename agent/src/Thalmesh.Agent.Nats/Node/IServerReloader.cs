namespace Thalmesh.Agent.Nats.Node;

/// <summary>Makes the node server re-read its config file.</summary>
public interface IServerReloader
{
    /// <summary>Signals the reload.</summary>
    Task ReloadAsync(CancellationToken ct);
}
