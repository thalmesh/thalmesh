using System.Security.Cryptography;

namespace Thalmesh.Identity.Pairing;

/// <summary>Mailbox ids (contracts 1.1).</summary>
public static class MailboxId
{
    /// <summary>The length of a new mailbox id.</summary>
    public const int Length = 20;

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    /// <summary>Draws a random mailbox id: 20 characters of lowercase base32 from the CSPRNG, never derived from the node id.</summary>
    public static string New()
    {
        var raw = RandomNumberGenerator.GetBytes(13); // 104 bits, 20 characters need 100
        var chars = new char[Length];
        for (var i = 0; i < Length; i++)
        {
            var bit = i * 5;
            var window = (raw[bit / 8] << 8) | (bit / 8 + 1 < raw.Length ? raw[bit / 8 + 1] : 0);
            chars[i] = Alphabet[(window >> (11 - bit % 8)) & 31];
        }

        return new string(chars);
    }
}
