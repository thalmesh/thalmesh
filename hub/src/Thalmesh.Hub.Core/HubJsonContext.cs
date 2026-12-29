using System.Text.Json.Serialization;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;
using Thalmesh.Hub.Service;

namespace Thalmesh.Hub;

/// <summary>Source-generated JSON for roster snapshots and hub settings (no reflection, AOT-safe).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectRequiredConstructorParameters = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(RosterSnapshot))]
[JsonSerializable(typeof(HubSettings))]
[JsonSerializable(typeof(ServiceOptions))]
internal sealed partial class HubJsonContext : JsonSerializerContext
{
}
