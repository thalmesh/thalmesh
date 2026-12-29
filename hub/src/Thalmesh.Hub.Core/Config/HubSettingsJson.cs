using System.Text.Json;

namespace Thalmesh.Hub.Config;

/// <summary>Reads hub settings from JSON (snake_case keys; unknown keys are errors).</summary>
public static class HubSettingsJson
{
    /// <summary>Parses settings; validation happens when rendering.</summary>
    public static HubSettings Decode(byte[] json, string what = "settings")
    {
        try
        {
            return JsonSerializer.Deserialize(json, HubJsonContext.Default.HubSettings)
                ?? throw new InvalidDataException($"{what}: empty");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{what}: {e.Message}", e);
        }
    }
}
