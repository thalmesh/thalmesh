using System.Text.Json;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.AotSmoke;

/// <summary>Runs the roster vectors: rejected records, scope version, nodes and hubs.</summary>
internal static class RosterSmoke
{
    internal static int Run(string dir, List<string> failures)
    {
        var file = Hex.Load(dir, "roster/roster.json");
        var root = new RootKey(file.GetProperty("scope").GetString()!, IdentityPublicKey.Parse(file.Bytes("root_public_key")));
        var now = file.GetProperty("now_unix_ms").GetInt64();
        var count = 0;
        foreach (var vector in file.GetProperty("cases").EnumerateArray())
        {
            var records = vector.ByteList("records").Select(r => SignedRecord.Parser.ParseFrom(r)).ToList();
            var result = RosterLoader.Load(root, records, now);
            var name = vector.GetProperty("name").GetString()!;
            if (Describe(result) != Expected(vector.GetProperty("expect")))
            {
                failures.Add("roster case " + name);
            }

            count++;
        }

        return count;
    }

    private static string Describe(LoadResult result)
    {
        var rejected = result.Rejected.OrderBy(r => r.Index).Select(r => $"{r.Index}:{r.Rule}");
        var nodes = result.Roster.Nodes().Select(n => n.Record.NodeId + "=" + n.KeyId);
        var hubs = result.Roster.Hubs().Select(h => h.Record.NodeId);
        return $"{string.Join(",", rejected)}|{result.Roster.ScopeRecord?.Version ?? 0UL}|{string.Join(",", nodes)}|{string.Join(",", hubs)}";
    }

    private static string Expected(JsonElement expect)
    {
        var rejected = expect.GetProperty("rejected").EnumerateArray().Select(r => $"{r.GetProperty("index").GetInt32()}:{r.GetProperty("rule").GetString()}");
        var nodes = expect.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("node_id").GetString() + "=" + n.GetProperty("key_id").GetString());
        var hubs = expect.GetProperty("hubs").EnumerateArray().Select(h => h.GetString());
        return $"{string.Join(",", rejected)}|{expect.GetProperty("scope_version").GetUInt64()}|{string.Join(",", nodes)}|{string.Join(",", hubs)}";
    }
}
