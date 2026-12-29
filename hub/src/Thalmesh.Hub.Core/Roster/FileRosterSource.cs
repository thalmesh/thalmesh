using System.Text.Json;

namespace Thalmesh.Hub.Roster;

/// <summary>Reads roster snapshots from JSON files, one per scope.</summary>
public sealed class FileRosterSource : IRosterSource
{
    private readonly IReadOnlyDictionary<string, string> paths;

    /// <summary>Creates a source; paths maps a scope id to its snapshot file.</summary>
    public FileRosterSource(IReadOnlyDictionary<string, string> paths)
    {
        this.paths = paths;
    }

    /// <inheritdoc />
    public async Task<RosterSnapshot> SnapshotAsync(string scope, CancellationToken ct = default)
    {
        if (!paths.TryGetValue(scope, out var path))
        {
            throw new InvalidDataException($"no roster file for scope \"{scope}\"");
        }

        var bytes = await File.ReadAllBytesAsync(path, ct);
        var s = Decode(bytes, path);
        if (s.Scope != scope)
        {
            throw new InvalidDataException($"{path}: holds scope \"{s.Scope}\", expected \"{scope}\"");
        }

        return s;
    }

    /// <summary>Parses and validates a snapshot; unknown fields are errors.</summary>
    public static RosterSnapshot Decode(byte[] json, string what = "roster")
    {
        RosterSnapshot? s;
        try
        {
            s = JsonSerializer.Deserialize(json, HubJsonContext.Default.RosterSnapshot);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{what}: {e.Message}", e);
        }

        if (s is null)
        {
            throw new InvalidDataException($"{what}: empty");
        }

        RosterValidation.Validate(s);
        return s;
    }
}
