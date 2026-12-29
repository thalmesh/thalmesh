using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Thalmesh.Agent.Host.Service;

/// <summary>
/// The path this executable was started by, kept as it is when it is a symlink. <see cref="Environment.ProcessPath"/>
/// resolves links, so behind a Homebrew-style link (bin/thalmesh-agent pointing into a versioned folder) the plist
/// would pin the versioned path, which an upgrade removes. The link survives the upgrade.
/// </summary>
[SupportedOSPlatform("macos")]
public static partial class InvokedPath
{
    /// <summary>The path this process was started by, or the resolved process path when that cannot be used.</summary>
    public static string? Current() => Choose(Native(), Environment.ProcessPath, Environment.CurrentDirectory);

    /// <summary>
    /// The invoked path, made absolute against cwd, when it leads to the same file as the resolved process path;
    /// else the process path. A path with ".." is not used: lexical and real resolution of it can differ.
    /// </summary>
    public static string? Choose(string? invoked, string? processPath, string cwd)
    {
        if (processPath is null || string.IsNullOrEmpty(invoked) || invoked.Split('/').Contains(".."))
        {
            return processPath;
        }

        var full = Path.GetFullPath(Path.Combine(cwd, invoked));
        return Real(full) is { } real && real == Real(processPath) ? full : processPath;
    }

    // The file a path leads to after its last component's links; null when it does not exist.
    private static string? Real(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? file.FullName : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    // dyld's copy of the path given to exec, before any link is resolved.
    private static string? Native()
    {
        var buffer = new byte[1024];
        var size = (uint)buffer.Length;
        if (NSGetExecutablePath(buffer, ref size) != 0)
        {
            buffer = new byte[size];
            if (NSGetExecutablePath(buffer, ref size) != 0)
            {
                return null;
            }
        }

        var end = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }

    [LibraryImport("libc", EntryPoint = "_NSGetExecutablePath")]
    private static partial int NSGetExecutablePath([Out] byte[] buffer, ref uint size);
}
