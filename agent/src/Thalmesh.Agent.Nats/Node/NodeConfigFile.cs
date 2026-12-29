namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// Writes the rendered node server config durably and atomically: a uniquely named temp file with mode 0600 (it holds
/// the node's leaf nkey seeds), fsynced, renamed over the config, and the folder fsynced; the temp file is removed if
/// anything fails. Remembers, per scope, which of the two spellings of the hub list the file holds.
/// </summary>
public sealed class NodeConfigFile(string path, NodeServerSettings settings)
{
    private readonly HashSet<string> alternate = new(StringComparer.Ordinal);

    /// <summary>The config file's path.</summary>
    public string Path => path;

    /// <summary>The settings rendered.</summary>
    public NodeServerSettings Settings => settings;

    /// <summary>True when the file holds the second spelling of the scope's hub list.</summary>
    public bool IsAlternate(string scope) => alternate.Contains(scope);

    /// <summary>Reads which spelling each scope has in the file on disk (after a restart); a missing file means the first.</summary>
    public void LoadSpellings()
    {
        alternate.Clear();
        if (!File.Exists(path))
        {
            return;
        }

        var text = File.ReadAllText(path);
        foreach (var scope in settings.Scopes)
        {
            if (text.Contains("\"" + NodeConfigRenderer.AlternateSpelling(scope.HubLeafUrls[0]) + "\"", StringComparison.Ordinal))
            {
                alternate.Add(scope.Scope);
            }
        }
    }

    /// <summary>Writes the config with the scope's hub list in the other spelling (the fail-back step).</summary>
    public Task FlipAsync(string scope)
    {
        var next = new HashSet<string>(alternate, StringComparer.Ordinal);
        if (!next.Remove(scope))
        {
            next.Add(scope);
        }

        return WriteAsync(next);
    }

    /// <summary>Writes the config with the spellings it has now.</summary>
    public Task WriteAsync() => WriteAsync(new HashSet<string>(alternate, StringComparer.Ordinal));

    private async Task WriteAsync(HashSet<string> spellings)
    {
        var text = NodeConfigRenderer.Render(settings, spellings.Contains);
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        var temp = System.IO.Path.Combine(folder, "." + System.IO.Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var stream = new FileStream(temp, options))
            {
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text), CancellationToken.None);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
            FileSync.Folder(folder);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }

        alternate.Clear();
        alternate.UnionWith(spellings);
    }
}
