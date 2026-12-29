using System.Text.Json.Serialization;

namespace Thalmesh.Hub.Config;

/// <summary>
/// What the roster does not say about a hub server: names, ports, paths, limits and the hub service's own users.
/// Host-local; it holds no secrets, only paths.
/// </summary>
public sealed record HubSettings
{
    /// <summary>Any stable id the install picks, never a host name.</summary>
    public required string ServerName { get; init; }

    /// <summary>Ping interval on the server; defaults to 5s so a sleeping peer is noticed within seconds.</summary>
    public string? PingInterval { get; init; }

    /// <summary>Missed pings before a peer counts as gone; defaults to 2.</summary>
    public int PingMax { get; init; }

    /// <summary>The client listener, for the hub service only: loopback.</summary>
    public required string Listen { get; init; }

    /// <summary>The monitoring listener, loopback, optional.</summary>
    public string? Monitor { get; init; }

    /// <summary>Where nodes connect their leaf link.</summary>
    public required string LeafListen { get; init; }

    /// <summary>The leaf address advertised to leaves, set explicitly (otherwise leaves learn other addresses).</summary>
    public required string LeafAdvertise { get; init; }

    /// <summary>The listener for apps; without TLS allowed on loopback only.</summary>
    [JsonPropertyName("websocket")]
    public WebSocketSettings? WebSocket { get; init; }

    /// <summary>TLS for the leaf and WebSocket listeners.</summary>
    public TlsSettings? Tls { get; init; }

    /// <summary>The JetStream store directory.</summary>
    public required string StoreDir { get; init; }

    /// <summary>Server-wide JetStream limits.</summary>
    public ServerLimits Limits { get => field ?? new(); init; } = new();

    /// <summary>
    /// The hub service's NKEY in the system account. nats-server does not re-check leaf links on a reload, so after a
    /// revocation the hub service closes the scope's leaf links through the system account and only valid nodes
    /// come back.
    /// </summary>
    public required string SystemUser { get; init; }

    /// <summary>The scopes this host is a hub of.</summary>
    public IReadOnlyList<ScopeSettings> Scopes { get => field ?? []; init; } = [];
}
