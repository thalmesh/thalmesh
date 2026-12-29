namespace Thalmesh.Agent.Nats.Node;

/// <summary>Says whether a hub's leaf listener answers.</summary>
public interface IHubProbe
{
    /// <summary>True when a connection to the URL's host and port opens in time.</summary>
    Task<bool> ReachableAsync(string url, CancellationToken ct);
}
