using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Host;

/// <summary>Source-generated JSON for the config file (AOT-safe), snake_case keys.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AgentConfig))]
[JsonSerializable(typeof(ScopeFile))]
internal sealed partial class AgentConfigJson : JsonSerializerContext
{
}
