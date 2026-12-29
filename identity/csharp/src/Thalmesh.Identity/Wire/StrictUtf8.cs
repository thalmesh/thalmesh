using System.Diagnostics.CodeAnalysis;
using System.Text.Unicode;
using Google.Protobuf;

namespace Thalmesh.Identity.Wire;

/// <summary>
/// Google.Protobuf decodes invalid UTF-8 in a string field with replacement characters, where Go and
/// Swift refuse the message, and a record that two languages read differently is a hole. This walks the
/// wire format of a message with a hand-written <see cref="WireSchema"/>, with no descriptors or
/// reflection (AOT-safe), and checks every string field strictly. Unknown fields are skipped, as Go
/// skips them. A message that is malformed otherwise passes here; the protobuf parser refuses it.
/// </summary>
internal static class StrictUtf8
{
    /// <summary>Parses <paramref name="data"/>; false when it is malformed or has a string field that is not valid UTF-8.</summary>
    internal static bool TryParse<T>(MessageParser<T> parser, ByteString data, WireSchema schema, [NotNullWhen(true)] out T? message)
        where T : class, IMessage<T>
    {
        message = null;
        if (!IsValid(data.Span, schema))
        {
            return false;
        }

        try
        {
            message = parser.ParseFrom(data);
            return true;
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    /// <summary>Parses a byte array, with the same checks.</summary>
    internal static bool TryParse<T>(MessageParser<T> parser, byte[] data, WireSchema schema, [NotNullWhen(true)] out T? message)
        where T : class, IMessage<T>
    {
        return TryParse(parser, ByteString.CopyFrom(data), schema, out message);
    }

    /// <summary>Fills <paramref name="message"/> from <paramref name="data"/> after the same check.</summary>
    internal static bool TryMerge(IMessage message, ByteString data, WireSchema schema)
    {
        if (!IsValid(data.Span, schema))
        {
            return false;
        }

        try
        {
            message.MergeFrom(data);
            return true;
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    /// <summary>True when every string field of <paramref name="wire"/> that <paramref name="schema"/> names is valid UTF-8.</summary>
    internal static bool IsValid(ReadOnlySpan<byte> wire, WireSchema schema)
    {
        var at = 0;
        var depth = 0;
        while (at < wire.Length)
        {
            if (!TryVarint(wire, ref at, out var tag))
            {
                return true;
            }

            var wireType = (int)(tag & 7);
            if (wireType != 2)
            {
                if (!Skip(wire, wireType, ref at, ref depth) || at > wire.Length)
                {
                    return true;
                }

                continue;
            }

            if (!TryLength(wire, ref at, out var length))
            {
                return true;
            }

            if (depth == 0 && !FieldOk(wire.Slice(at, length), (int)(tag >> 3), schema))
            {
                return false;
            }

            at += length;
        }

        return true;
    }

    /// <summary>Skips a value that is not length-delimited; false when the wire type is unknown or a group ends without a start.</summary>
    private static bool Skip(ReadOnlySpan<byte> wire, int wireType, ref int at, ref int depth)
    {
        switch (wireType)
        {
            case 0:
                return TryVarint(wire, ref at, out _);
            case 1:
                at += 8;
                return true;
            case 5:
                at += 4;
                return true;
            case 3:
                depth++;
                return true;
            case 4:
                return --depth >= 0;
            default:
                return false;
        }
    }

    private static bool FieldOk(ReadOnlySpan<byte> value, int field, WireSchema schema)
    {
        if (Array.IndexOf(schema.Strings, field) >= 0)
        {
            return Utf8.IsValid(value);
        }

        foreach (var (nested, sub) in schema.Nested)
        {
            if (nested == field)
            {
                return IsValid(value, sub);
            }
        }

        return true;
    }

    private static bool TryLength(ReadOnlySpan<byte> wire, ref int at, out int length)
    {
        length = 0;
        if (!TryVarint(wire, ref at, out var value) || value > (ulong)(wire.Length - at))
        {
            return false;
        }

        length = (int)value;
        return true;
    }

    private static bool TryVarint(ReadOnlySpan<byte> wire, ref int at, out ulong value)
    {
        value = 0;
        for (var shift = 0; shift < 70 && at < wire.Length; shift += 7)
        {
            var b = wire[at++];
            if (shift < 64)
            {
                value |= (ulong)(b & 0x7f) << shift;
            }

            if (b < 0x80)
            {
                return true;
            }
        }

        return false;
    }
}
