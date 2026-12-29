using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Thalmesh.Identity.Keys;

/// <summary>
/// Makes writes durable: a file's data, and a directory's entries after a rename or removal in it. On macOS a
/// plain fsync does not flush the drive's cache, so F_FULLFSYNC is used there (Go's File.Sync does the
/// same). .NET has no way to open a directory as a stream, so this calls libc's open, fsync, fcntl and
/// close directly; the signatures use only blittable types, so no marshalling code is generated (AOT-safe).
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class FileSync
{
    private const int FullFsync = 51; // F_FULLFSYNC on macOS

    /// <summary>Flushes <paramref name="handle"/>'s data to the drive.</summary>
    internal static void Sync(SafeFileHandle handle)
    {
        var fd = (int)handle.DangerousGetHandle();
        if (!FullSync(fd))
        {
            throw new IOException("fsync failed", Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>Flushes the entries of <paramref name="directory"/>, so a rename or removal in it survives a power loss.</summary>
    internal static void SyncDirectory(string directory)
    {
        var path = Marshal.StringToCoTaskMemUTF8(directory);
        try
        {
            var fd = Open(path, 0);
            if (fd < 0)
            {
                throw new IOException("cannot open directory " + directory, Marshal.GetLastPInvokeError());
            }

            try
            {
                if (!FullSync(fd))
                {
                    throw new IOException("fsync of directory failed " + directory, Marshal.GetLastPInvokeError());
                }
            }
            finally
            {
                Close(fd);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    private static bool FullSync(int fd)
    {
        if (OperatingSystem.IsMacOS() && Fcntl(fd, FullFsync) == 0)
        {
            return true;
        }

        return Fsync(fd) == 0;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(nint path, int flags);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int fd);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Fcntl(int fd, int command);
}
