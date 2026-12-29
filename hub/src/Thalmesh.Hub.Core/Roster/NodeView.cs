using System.Text.Json.Serialization;

namespace Thalmesh.Hub.Roster;

/// <summary>The part of a valid NodeRecord the hub uses.</summary>
public sealed record NodeView
{
    /// <summary>The node id, unique within the scope.</summary>
    public required string Id { get; init; }

    /// <summary>The device kind: <see cref="DeviceKind.Node"/> or <see cref="DeviceKind.App"/>.</summary>
    public required string Kind { get; init; }

    /// <summary>The node's random mailbox id in this scope.</summary>
    public required string Mailbox { get; init; }

    /// <summary>The node's NATS user public NKEY in this scope ("U...").</summary>
    [JsonPropertyName("nkey")]
    public required string NKey { get; init; }

    /// <summary>Roles this node may hold.</summary>
    public IReadOnlyList<string> Roles { get => field ?? []; init; } = [];

    /// <summary>Hubs only: the URLs nodes dial for the leaf link.</summary>
    public IReadOnlyList<string> LeafUrls { get => field ?? []; init; } = [];

    /// <summary>Hubs only: the NATS user the hub service uses to reach the other hubs over WebSocket.</summary>
    public string? PeerNatsUser { get; init; }

    /// <summary>Hubs only: the WebSocket URLs apps dial.</summary>
    public IReadOnlyList<string> AppUrls { get => field ?? []; init; } = [];
}
