using System.Security.Cryptography;
using System.Text;

namespace Thalmesh.Identity.Pairing;

/// <summary>
/// The check of a hub CA before it goes into a signed bundle: only CERTIFICATE blocks, each a CA, and nothing but
/// whitespace around and between them, laid out as the device's PEM reader wants. The device refuses a bundle whose hub CA is anything else.
/// </summary>
internal static class HubCaPem
{
    /// <summary>Throws <see cref="ArgumentException"/> unless <paramref name="pem"/> passes.</summary>
    public static void Check(ReadOnlySpan<byte> pem)
    {
        var rest = Encoding.UTF8.GetString(pem);
        var n = 0;
        while (PemEncoding.TryFind(rest, out var fields))
        {
            n++;
            if (!string.IsNullOrWhiteSpace(rest[..fields.Location.Start]))
            {
                throw new ArgumentException($"hub CA PEM: unexpected data before block {n}");
            }

            if (!StrictLines(rest, fields))
            {
                throw new ArgumentException($"hub CA PEM: block {n} is not set out as the device reads it");
            }

            if (!rest[fields.Label].SequenceEqual("CERTIFICATE"))
            {
                throw new ArgumentException($"hub CA PEM: block {n} is not a CERTIFICATE");
            }

            if (!IsCa(rest[fields.Base64Data].ToString()))
            {
                throw new ArgumentException($"hub CA PEM: block {n} is not a CA certificate");
            }

            rest = rest[fields.Location.End..];
        }

        if (n == 0 || !string.IsNullOrWhiteSpace(rest))
        {
            throw new ArgumentException("hub CA PEM: no CERTIFICATE block, or unexpected data after the last");
        }
    }

    // The device's pem.Decode wants BEGIN and END at the start of a line, and BEGIN's dashes followed by the line end.
    private static bool StrictLines(string text, PemFields fields)
    {
        var (start, length) = fields.Location.GetOffsetAndLength(text.Length);
        var afterBegin = start + "-----BEGIN ".Length + fields.Label.GetOffsetAndLength(text.Length).Length + "-----".Length;
        var end = text.LastIndexOf("-----END", start + length - 1, StringComparison.Ordinal);
        return (start == 0 || text[start - 1] == '\n')
            && afterBegin < text.Length && text[afterBegin] is '\r' or '\n'
            && end > 0 && text[end - 1] == '\n';
    }

    private static bool IsCa(string base64)
    {
        try
        {
            return HubCaCertificate.IsCa(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
