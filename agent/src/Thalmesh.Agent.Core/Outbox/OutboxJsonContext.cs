using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Outbox;

/// <summary>Source-generated JSON for OUTBOX values (no reflection, AOT-safe).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(OutboxEntry))]
internal sealed partial class OutboxJsonContext : JsonSerializerContext
{
}
