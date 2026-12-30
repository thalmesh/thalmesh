using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>The part of nats-server's /varz the agent reads.</summary>
internal sealed record VarzDoc([property: JsonPropertyName("config_load_time")] DateTimeOffset ConfigLoadTime);
