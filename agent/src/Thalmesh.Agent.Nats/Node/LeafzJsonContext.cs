using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>Source-generated JSON for /leafz and /varz (AOT-safe).</summary>
[JsonSerializable(typeof(LeafzDoc))]
[JsonSerializable(typeof(VarzDoc))]
internal sealed partial class LeafzJsonContext : JsonSerializerContext
{
}
