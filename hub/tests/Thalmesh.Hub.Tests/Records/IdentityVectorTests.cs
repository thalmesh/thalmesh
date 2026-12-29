using System.Text.Json;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>
/// The hub against the identity reference's shared roster vectors (identity/testdata/roster/roster.json, copied here).
/// Each case's records are put through the hub's own put checks in the given order and in 200 random orders, with put
/// passes repeated until nothing new is stored (a record whose signer is not known yet is accepted once it is); the
/// evaluated roster must equal what roster.Load expects every time (contract 3.3, storage is monotone).
/// </summary>
public sealed class IdentityVectorTests
{
    private const int Orders = 200;
    private static readonly JsonDocument Vectors = JsonDocument.Parse(File.ReadAllBytes(TestData.File("identity-roster.json")));

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var c in Vectors.RootElement.GetProperty("cases").EnumerateArray())
        {
            data.Add(c.GetProperty("name").GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryArrivalOrderEndsWhereLoadDoes(string name)
    {
        var root = Vectors.RootElement;
        var c = root.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        var records = c.GetProperty("records").EnumerateArray().Select(h => Convert.FromHexString(h.GetString()!)).ToList();
        var rng = new Random(name.Length * 7919);
        for (var order = 0; order <= Orders; order++)
        {
            var shuffled = order == 0 ? records : records.OrderBy(_ => rng.Next()).ToList();
            var (state, verifier) = Replay(shuffled);
            try
            {
                AssertMatches(c.GetProperty("expect"), state, verifier);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"case '{name}', order {order}: {e.Message}", e);
            }
        }
    }

    [Fact]
    public void TheCopyMatchesTheIdentityVectorsWhenTheyAreInTheTree()
    {
        var original = Path.Combine(TestData.RepoRoot, "identity/testdata/roster/roster.json");
        if (File.Exists(original))
        {
            Assert.Equal(File.ReadAllText(original), File.ReadAllText(TestData.File("identity-roster.json")));
        }
    }

    private static (RosterState State, RecordVerifier Verifier) Replay(List<byte[]> records)
    {
        var root = Vectors.RootElement;
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now_unix_ms").GetInt64()));
        var verifier = new RecordVerifier(root.GetProperty("scope").GetString()!, Convert.FromHexString(root.GetProperty("root_public_key").GetString()!), clock);
        var book = new RosterBook(verifier);
        ulong revision = 0;
        bool stored;
        do
        {
            stored = false;
            foreach (var bytes in records)
            {
                // The hub's put path: the cheap checks with the known signers, then the book's checks.
                if (PutPrecheck.Check(bytes, RosterStore.SignersOf(book.State, verifier.RootKeyId), out var parsed) is not null)
                {
                    continue;
                }

                var r = parsed!;
                var (v, outcome) = book.Check(r);
                if (v.Ok && outcome == PutOutcome.Stored)
                {
                    book.Set(v.Key, ++revision, r);
                    stored = true;
                }
            }
        }
        while (stored);

        return (book.State, verifier);
    }

    private static void AssertMatches(JsonElement expect, RosterState s, RecordVerifier v)
    {
        Assert.Equal(Strings(expect, "admins"), s.Admins.Keys.Where(k => s.ValidAdmin(k) is not null).Order(StringComparer.Ordinal).ToList());
        Assert.Equal(Strings(expect, "revoked"), s.RevokedKeys().Order(StringComparer.Ordinal).ToList());
        Assert.Equal(Nodes(expect), s.ValidNodes().Select(n => $"{n.NodeId}:{RosterState.Hex(n.KeyId)}").Order(StringComparer.Ordinal).ToList());
        Assert.Equal(Strings(expect, "hubs", sort: false), s.Scope?.Hubs.Where(h => s.ValidNode(h) is not null).ToList() ?? []);
        Assert.Equal(EpochKeys(expect), EpochKeys(s));
        Assert.Equal(expect.GetProperty("scope_version").GetUInt64(), s.Scope?.Version ?? 0);
        var claims = expect.GetProperty("claims").EnumerateArray().Select(c =>
            $"{c.GetProperty("host_node").GetString()}:{c.GetProperty("scheduler_role").GetString()}:{c.GetProperty("epoch").GetUInt64()}:{c.GetProperty("conflict").GetBoolean()}");
        Assert.Equal(claims, s.Roster.Claims().Select(c => $"{c.HostNode}:{c.SchedulerRole}:{c.Epoch}:{c.Conflict}"));
        if (expect.TryGetProperty("leases", out var leases))
        {
            var scope = Vectors.RootElement.GetProperty("scope").GetString()!;
            foreach (var l in leases.EnumerateArray())
            {
                var record = SignedRecord.Parser.ParseFrom(Convert.FromHexString(l.GetProperty("record").GetString()!));
                Assert.Equal(l.GetProperty("valid").GetBoolean(), LeaseRules.Verify(record, s, scope, v).Lease is not null);
            }
        }
    }

    private static List<string> Strings(JsonElement e, string name, bool sort = true)
    {
        var list = e.GetProperty(name).EnumerateArray().Select(x => x.GetString()!).ToList();
        return sort ? list.Order(StringComparer.Ordinal).ToList() : list;
    }

    private static List<string> Nodes(JsonElement e) => e.GetProperty("nodes").EnumerateArray()
        .Select(n => $"{n.GetProperty("node_id").GetString()}:{n.GetProperty("key_id").GetString()}")
        .Order(StringComparer.Ordinal).ToList();

    private static SortedDictionary<string, string> EpochKeys(JsonElement e)
    {
        var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in e.GetProperty("current_epoch_keys").EnumerateObject())
        {
            d[p.Name] = p.Value.GetString()!;
        }

        return d;
    }

    private static SortedDictionary<string, string> EpochKeys(RosterState s)
    {
        var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in s.ValidNodes())
        {
            if (s.CurrentEpoch(n.NodeId) is { } e)
            {
                d[n.NodeId] = e.EpochKeyId.ToString();
            }
        }

        return d;
    }
}
