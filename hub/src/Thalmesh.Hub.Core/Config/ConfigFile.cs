namespace Thalmesh.Hub.Config;

/// <summary>Writes a rendered config so that a reading server never sees half a file, and a crash loses nothing.</summary>
public static class ConfigFile
{
    /// <summary>
    /// Writes text to path through a temporary file (mode 0600, fsynced) and a rename, then fsyncs the directory;
    /// returns true when the content changed.
    /// </summary>
    public static async Task<bool> WriteAtomicAsync(string path, string text, CancellationToken ct = default)
    {
        if (File.Exists(path) && await File.ReadAllTextAsync(path, ct) == text)
        {
            return false;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Environment.ProcessId}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (var f = new FileStream(tmp, options))
        {
            await f.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text), ct);
            f.Flush(flushToDisk: true);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); // also when a stale tmp existed
        }

        File.Move(tmp, path, overwrite: true);
        SyncDirectory(dir);
        return true;
    }

    private static void SyncDirectory(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var handle = File.OpenHandle(dir, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.None);
            RandomAccess.FlushToDisk(handle);
        }
        catch (UnauthorizedAccessException)
        {
            // Some platforms do not let a directory be opened for a flush; the file itself was flushed.
        }
    }
}
