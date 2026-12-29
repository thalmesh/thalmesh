namespace Thalmesh.Agent.Host;

/// <summary>
/// Files that hold secrets or the pinned trust anchor (seeds, scope files): read only when they are regular files,
/// not symlinks, with no rights for group or others, in a folder that group and others cannot write to; written to a
/// temp file, fsynced and renamed, so a crash never leaves a half-written file behind.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public static class PrivateFiles
{
    private const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode OthersWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    /// <summary>Throws <see cref="InvalidDataException"/> unless path is a private regular file in a private folder.</summary>
    public static void Check(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null)
        {
            throw new InvalidDataException(path + " is a symlink; it must be a regular file");
        }

        if ((info.UnixFileMode & Others) != 0)
        {
            throw new InvalidDataException(path + " may be read or written by others; it must be mode 0600");
        }

        var folder = info.Directory!;
        if (folder.LinkTarget is not null || (folder.UnixFileMode & OthersWrite) != 0)
        {
            throw new InvalidDataException(folder.FullName + " may be written by others or is a symlink");
        }
    }

    /// <summary>Reads a private file's text after <see cref="Check"/>.</summary>
    public static string Read(string path)
    {
        Check(path);
        return File.ReadAllText(path);
    }

    /// <summary>Writes text to path through a temp file (mode 0600, fsynced) and a rename; creates the folder 0700.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temp = Path.Combine(folder, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
            Thalmesh.Agent.Nats.Node.FileSync.Folder(folder);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
