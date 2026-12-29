using Google.Protobuf;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>Reads &lt;state&gt;/roster/&lt;scope&gt;.records: length-delimited SignedRecords (e.g. from a join bundle).</summary>
public sealed class FileRosterSource(string stateDir) : IRosterSource
{
    /// <inheritdoc/>
    public IReadOnlyList<SignedRecord> Records(string scope)
    {
        var path = PathOf(scope);
        if (!File.Exists(path))
        {
            return [];
        }

        using var file = File.OpenRead(path);
        var records = new List<SignedRecord>();
        while (file.Position < file.Length)
        {
            records.Add(SignedRecord.Parser.ParseDelimitedFrom(file));
        }

        return records;
    }

    /// <summary>Writes records for a scope (tests and the join step).</summary>
    public void Write(string scope, IEnumerable<SignedRecord> records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(scope))!);
        using var file = File.Create(PathOf(scope));
        foreach (var record in records)
        {
            record.WriteDelimitedTo(file);
        }
    }

    private string PathOf(string scope) => Path.Combine(stateDir, "roster", scope + ".records");
}
