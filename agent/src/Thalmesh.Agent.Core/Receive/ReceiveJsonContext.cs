using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Receive;

/// <summary>Source-generated JSON for INBOX and LANES values (AOT-safe).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(InboxRecord))]
[JsonSerializable(typeof(LaneRecord))]
internal sealed partial class ReceiveJsonContext : JsonSerializerContext
{
}
