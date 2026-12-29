using System.Text.Json;

namespace Thalmesh.Identity.Tests;

/// <summary>Reads the shared vector files in identity/testdata (copied next to the test assembly).</summary>
internal static class VectorFile
{
    internal static JsonElement Load(string relativePath)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "testdata", relativePath);
        return JsonDocument.Parse(File.ReadAllBytes(path)).RootElement;
    }

    internal static byte[] Bytes(this JsonElement element, string property)
    {
        return Convert.FromHexString(element.GetProperty(property).GetString()!);
    }

    internal static IEnumerable<byte[]> ByteList(this JsonElement element, string property)
    {
        return element.GetProperty(property).EnumerateArray().Select(e => Convert.FromHexString(e.GetString()!)).ToList();
    }

    internal static string Text(this JsonElement element, string property) => element.GetProperty(property).GetString()!;

    internal static bool Flag(this JsonElement element, string property) => element.GetProperty(property).GetBoolean();

    internal static IEnumerable<JsonElement> Items(this JsonElement element, string property)
    {
        return element.GetProperty(property).EnumerateArray().ToList();
    }
}
