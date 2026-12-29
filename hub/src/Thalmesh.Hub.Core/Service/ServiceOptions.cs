namespace Thalmesh.Hub.Service;

/// <summary>How `thalmesh-hub run` finds the hub server, its config and the service's credentials. Paths only.</summary>
public sealed record ServiceOptions
{
    /// <summary>The hub settings file (JSON).</summary>
    public required string Settings { get; init; }

    /// <summary>The hub server's config file, which the service renders and the server reads.</summary>
    public required string HubConf { get; init; }

    /// <summary>The nats-server binary, used to signal a reload.</summary>
    public required string NatsServer { get; init; }

    /// <summary>The hub server's pid file.</summary>
    public required string PidFile { get; init; }

    /// <summary>The seed file of the hub service's system-account user, which closes leaf links after a revocation.</summary>
    public required string SystemSeedFile { get; init; }

    /// <summary>
    /// Optional: the host's node server (LOCAL account, URL and the seed file of the local user hub), where the node
    /// agent signs this hub's leases. Without it the lease loop does not run.
    /// </summary>
    public LocalAgentOptions? LocalAgent { get; init; }

    /// <summary>Per scope: the service and state users' seed files, the root key and optional bootstrap records.</summary>
    public IReadOnlyList<ServiceScope> Scopes { get => field ?? []; init; } = [];
}
