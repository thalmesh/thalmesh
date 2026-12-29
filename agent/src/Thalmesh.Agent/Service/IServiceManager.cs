namespace Thalmesh.Agent.Host.Service;

/// <summary>
/// Installs, removes and reports the node's services (its nats-server and the agent) on one system. A failure throws
/// <see cref="ServiceException"/>.
/// </summary>
public interface IServiceManager
{
    /// <summary>Installs (or reinstalls) both services and starts them: the server first, then the agent.</summary>
    Task InstallAsync(ServiceSpec spec, CancellationToken ct);

    /// <summary>Stops and removes both services, the agent first; does nothing for one that is not installed.</summary>
    Task UninstallAsync(CancellationToken ct);

    /// <summary>Reads the state of each service.</summary>
    Task<IReadOnlyList<ServiceStatus>> StatusAsync(CancellationToken ct);
}
