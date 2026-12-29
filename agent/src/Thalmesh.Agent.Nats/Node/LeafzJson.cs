using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>The part of nats-server's /leafz the agent reads.</summary>
internal sealed record LeafzDoc(
    [property: JsonPropertyName("server_id")] string? ServerId,
    [property: JsonPropertyName("leafs")] List<LeafzEntry>? Leafs);
