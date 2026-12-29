namespace Thalmesh.Hub.Config;

/// <summary>The host's part in one scope it is a hub of.</summary>
public sealed record ScopeSettings
{
    /// <summary>The scope id.</summary>
    public required string Scope { get; init; }

    /// <summary>The host's node id in the scope's roster; it must be one of the scope's hubs.</summary>
    public required string Node { get; init; }

    /// <summary>The hub service's NKEY in the scope account: MAIL management and serving the hub API.</summary>
    public required string ServiceUser { get; init; }

    /// <summary>
    /// The hub service's NKEY in the hub-only account &lt;scope&gt;-hub, which holds ROSTER and LEASE. A second key,
    /// because nats-server refuses one nkey in two accounts.
    /// </summary>
    public required string StateUser { get; init; }

    /// <summary>The scope account's JetStream limits.</summary>
    public AccountLimits Limits { get => field ?? new(); init; } = new();
}
