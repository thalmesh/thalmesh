using System.Globalization;
using System.Text;

namespace Thalmesh.Hub.Config;

/// <summary>
/// Writes nats-server config text with a stable layout: two-space indents, every string quoted, keys in the order
/// they are written. Values reaching it are validated to printable ASCII, so JSON-style quoting is exact.
/// </summary>
internal sealed class ConfWriter
{
    private readonly StringBuilder b = new();
    private int depth;

    public void Line(string text)
    {
        b.Append(' ', depth * 2).Append(text).Append('\n');
    }

    public void Comment(string text) => Line("# " + text);

    public void Str(string key, string value) => Line($"{key}: {Q(value)}");

    public void Raw(string key, string value) => Line($"{key}: {value}");

    public void Int(string key, int value) => Raw(key, value.ToString(CultureInfo.InvariantCulture));

    public void Open(string key)
    {
        Line(key + " {");
        depth++;
    }

    public void OpenList(string key)
    {
        Line(key + ": [");
        depth++;
    }

    public void OpenItem()
    {
        Line("{");
        depth++;
    }

    public void Close(string end)
    {
        depth--;
        Line(end);
    }

    public void StrList(string key, IEnumerable<string> values) =>
        Line($"{key}: [{string.Join(", ", values.Select(Q))}]");

    public override string ToString() => b.ToString();

    public static string Q(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (var c in s)
        {
            if (c is '"' or '\\')
            {
                sb.Append('\\');
            }

            if (c < 0x20 || c > 0x7e)
            {
                throw new InvalidDataException($"config value \"{s}\" is not printable ASCII");
            }

            sb.Append(c);
        }

        return sb.Append('"').ToString();
    }
}
