namespace Thalmesh.Agent.Host.Service;

/// <summary>Finds the nats-server the server service runs: next to the agent's executable, else on PATH.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public static class NatsServerPath
{
    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>
    /// The first executable nats-server next to the agent or in a PATH folder, as found (a symlink is kept, so an
    /// upgrade behind it needs no reinstall). Throws when there is none.
    /// </summary>
    public static string Find(string agentExecutable, string? pathVariable)
    {
        var folders = new List<string> { Path.GetDirectoryName(agentExecutable)! };
        folders.AddRange((pathVariable ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries).Where(d => d.StartsWith('/')));
        foreach (var folder in folders)
        {
            var candidate = Path.Combine(folder, "nats-server");
            if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) & AnyExecute) != 0)
            {
                return candidate;
            }
        }

        throw new ServiceException("nats-server is neither next to " + agentExecutable + " nor on PATH; install it (it runs as the node's server), then run service install again");
    }
}
