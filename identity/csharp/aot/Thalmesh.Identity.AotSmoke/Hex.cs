using System.Text.Json;

namespace Thalmesh.Identity.AotSmoke;

/// <summary>Helpers to read the hex byte strings of the vector files.</summary>
internal static class Hex
{
    internal static JsonElement Load(string dir, string relative)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, relative))).RootElement;
    }

    internal static byte[] Bytes(this JsonElement element, string property)
    {
        return Convert.FromHexString(element.GetProperty(property).GetString()!);
    }

    internal static List<byte[]> ByteList(this JsonElement element, string property)
    {
        return element.GetProperty(property).EnumerateArray().Select(e => Convert.FromHexString(e.GetString()!)).ToList();
    }
}
