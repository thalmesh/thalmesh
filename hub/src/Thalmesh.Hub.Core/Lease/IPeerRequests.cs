using NATS.Client.Core;

namespace Thalmesh.Hub.Lease;

/// <summary>Requests to a scope's hubs: the targets in hub order and the first answer of a target's connections.</summary>
public interface IPeerRequests
{
    /// <summary>This hub's node id.</summary>
    string Self { get; }

    /// <summary>The scope's hubs in ScopeRecord order, each with the connections to try.</summary>
    List<(string Hub, List<INatsConnection> Conns)> Targets();

    /// <summary>The first answer any of the connections gives, or null when none answers.</summary>
    Task<byte[]?> RequestAsync(List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null);
}
