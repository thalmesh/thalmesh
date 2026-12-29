using System.Runtime.CompilerServices;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Tests;

/// <summary>Locates test data and tools from the test sources.</summary>
internal static class TestData
{
    public static string SourceDir([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    public static string Dir => Path.Combine(SourceDir(), "testdata");

    public static string RepoRoot => Path.GetFullPath(Path.Combine(SourceDir(), "../../.."));

    public static string File(string name) => Path.Combine(Dir, name);

    public static RosterSnapshot Roster(string scope) =>
        FileRosterSource.Decode(System.IO.File.ReadAllBytes(File($"roster-{scope}.json")));

    public static HubSettings Settings() =>
        HubSettingsJson.Decode(System.IO.File.ReadAllBytes(File("settings-hub.json")));

    /// <summary>nats-server from the repo's .tools, else from PATH, else null.</summary>
    public static string? NatsServer()
    {
        var local = Path.Combine(RepoRoot, ".tools/bin/nats-server");
        if (System.IO.File.Exists(local))
        {
            return local;
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'))
        {
            var p = Path.Combine(dir, "nats-server");
            if (System.IO.File.Exists(p))
            {
                return p;
            }
        }

        return null;
    }
}
