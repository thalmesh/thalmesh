namespace Thalmesh.Hub.Roster;

/// <summary>Checks NATS NKEY public keys without pulling in a crypto library.</summary>
public static class NKeys
{
    private const byte UserPrefix = 20 << 3; // encodes as 'U'
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>True when s is a well-formed user public key: base32, prefix U, 32-byte key, valid CRC-16.</summary>
    public static bool IsUserPublicKey(string? s)
    {
        if (s is null || s.Length != 56 || s[0] != 'U')
        {
            return false;
        }

        var raw = Base32Decode(s);
        if (raw is null || raw.Length != 35 || raw[0] != UserPrefix)
        {
            return false;
        }

        var crc = (ushort)(raw[33] | (raw[34] << 8));
        return Crc16(raw.AsSpan(0, 33)) == crc;
    }

    private static byte[]? Base32Decode(string s)
    {
        var bytes = new List<byte>(s.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in s)
        {
            var v = Alphabet.IndexOf(c);
            if (v < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | v;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)(buffer >> bits));
                buffer &= (1 << bits) - 1;
            }
        }

        return bytes.ToArray();
    }

    // CRC-16/XMODEM, as the nkeys library uses.
    private static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }

        return crc;
    }
}
