using System.Runtime.InteropServices;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>fsync of a folder, so a rename into it survives a power cut (macOS and Linux).</summary>
public static partial class FileSync
{
    private const int ReadOnly = 0;

    /// <summary>Flushes a folder's entries to disk; a no-op on Windows.</summary>
    public static void Folder(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var fd = Open(path, ReadOnly);
        if (fd < 0)
        {
            throw new IOException("open of " + path + " failed, errno " + Marshal.GetLastPInvokeError());
        }

        try
        {
            if (Fsync(fd) != 0)
            {
                throw new IOException("fsync of " + path + " failed, errno " + Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            _ = Close(fd);
        }
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int Fsync(int fd);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int fd);
}
