using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Thalmesh.Identity.Keys;

/// <summary>
/// Key files are PKCS#8 in PEM ("PRIVATE KEY"), mode 0600, written to a temporary file, synced (F_FULLFSYNC
/// on macOS), renamed into place and the directory synced (contracts 1.2: plain files under the agent's
/// state dir, no Keychain).
/// </summary>
[UnsupportedOSPlatform("windows")]
public static class KeyFile
{
    private const string Label = "PRIVATE KEY";

    /// <summary>Writes a PKCS#8 DER private key to <paramref name="path"/> atomically.</summary>
    public static void Write(string path, ReadOnlySpan<byte> pkcs8)
    {
        var chars = PemEncoding.Write(Label, pkcs8);
        var bytes = new byte[chars.Length + 1];
        try
        {
            System.Text.Encoding.ASCII.GetBytes(chars, bytes);
            bytes[^1] = (byte)'\n';
            WriteSecret(path, bytes);
        }
        finally
        {
            Array.Clear(chars);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Writes <paramref name="data"/> to <paramref name="path"/> with mode 0600: to a temporary file in the
    /// same directory, synced, renamed into place, and the directory synced.
    /// </summary>
    public static void WriteSecret(string path, ReadOnlySpan<byte> data)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temp = Path.Combine(dir, ".key-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        try
        {
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(data);
                stream.Flush();
                FileSync.Sync(stream.SafeFileHandle);
            }

            File.Move(temp, path, overwrite: true);
            FileSync.SyncDirectory(dir);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Returns the PKCS#8 DER from a key file.</summary>
    public static byte[] Read(string path)
    {
        var text = File.ReadAllText(path);
        if (!PemEncoding.TryFind(text, out var fields) || !text.AsSpan(fields.Label).SequenceEqual(Label))
        {
            throw new InvalidDataException("not a PEM PRIVATE KEY file");
        }

        return Convert.FromBase64String(text.AsSpan(fields.Base64Data).ToString());
    }
}
