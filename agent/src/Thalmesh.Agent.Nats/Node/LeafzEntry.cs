using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>One leaf of /leafz.</summary>
internal sealed record LeafzEntry(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("account")] string? Account,
    [property: JsonPropertyName("ip")] string? Ip,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("id")] ulong Id);
