using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Seal;

namespace Thalmesh.Identity.Epoch;

/// <summary>
/// Keeps epoch keys as files &lt;epoch_key_id hex&gt;.key (contracts 1.2): PKCS#8 PEM, mode 0600. Two sidecars
/// hold unix milliseconds, so the deletion rule does not depend on file times: &lt;id&gt;.created, and
/// &lt;id&gt;.superseded once the key's successor was published. Every write is atomic and synced, and so is
/// the directory.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class EpochFileStore(string dir) : IEpochKeys
{
    /// <summary>Writes the key, synced, before anything publishes it. The sidecars come first: List finds keys by their .key file.</summary>
    public void Save(EpochKeyPair key)
    {
        KeyFile.WriteSecret(PathOf(key.Id, ".created"), Milliseconds(key.CreatedAtUnixMs));
        if (key.SupersededAtUnixMs != 0)
        {
            KeyFile.WriteSecret(PathOf(key.Id, ".superseded"), Milliseconds(key.SupersededAtUnixMs));
        }

        var der = key.ToPkcs8();
        try
        {
            KeyFile.Write(PathOf(key.Id, ".key"), der);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(der);
        }
    }

    /// <summary>Records when the key's successor was published.</summary>
    public void MarkSuperseded(KeyId id, long atUnixMs)
    {
        KeyFile.WriteSecret(PathOf(id, ".superseded"), Milliseconds(atUnixMs));
    }

    /// <summary>
    /// Loads every stored key. A key file that cannot be read does not stop it: that key is left out and
    /// reported in Unreadable, so rotation and the deletion of the other keys go on.
    /// </summary>
    public (IReadOnlyList<EpochKeyPair> Keys, IReadOnlyList<string> Unreadable) List()
    {
        var keys = new List<EpochKeyPair>();
        var unreadable = new List<string>();
        if (!Directory.Exists(dir))
        {
            return (keys, unreadable);
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*.key").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith('.'))
            {
                continue;
            }

            try
            {
                if (!KeyId.TryParse(Path.GetFileNameWithoutExtension(name), out var id))
                {
                    throw new FormatException("name is not a key id");
                }

                keys.Add(Load(id));
            }
            catch (Exception e) when (IsUnreadable(e))
            {
                unreadable.Add($"{name}: {e.Message}");
            }
        }

        return (keys, unreadable);
    }

    /// <summary>Removes a key and its sidecars, then syncs the directory. Copies in memory are the caller's to drop.</summary>
    public void Delete(KeyId id)
    {
        foreach (var extension in new[] { ".key", ".created", ".superseded" })
        {
            File.Delete(PathOf(id, extension));
        }

        FileSync.SyncDirectory(dir);
    }

    /// <summary>Loads the key a RecipientWrap names; receivers never try keys.</summary>
    public bool TryGet(KeyId id, out EpochKeyPair key)
    {
        try
        {
            key = Load(id);
            return true;
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            key = null!;
            return false;
        }
    }

    private static bool IsUnreadable(Exception e)
    {
        return e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException
            or OverflowException or CryptographicException;
    }

    private static byte[] Milliseconds(long value) => System.Text.Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture) + "\n");

    private static long ReadMilliseconds(string path) => long.Parse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture);

    private EpochKeyPair Load(KeyId id)
    {
        var der = KeyFile.Read(PathOf(id, ".key"));
        EpochKeyPair key;
        try
        {
            key = EpochKeyPair.FromPkcs8(der, ReadMilliseconds(PathOf(id, ".created")));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(der);
        }

        if (key.Id != id)
        {
            throw new InvalidDataException("key file name does not match its key");
        }

        var superseded = PathOf(id, ".superseded");
        if (File.Exists(superseded))
        {
            key.SupersededAtUnixMs = ReadMilliseconds(superseded);
        }

        return key;
    }

    private string PathOf(KeyId id, string extension) => Path.Combine(dir, id + extension);
}
