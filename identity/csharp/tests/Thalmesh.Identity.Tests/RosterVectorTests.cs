using System.Text.Json;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

public class RosterVectorTests
{
    private static readonly JsonElement File = VectorFile.Load("roster/roster.json");

    internal static RootKey Root() => new(File.Text("scope"), IdentityPublicKey.Parse(File.Bytes("root_public_key")));

    internal static long Now() => File.GetProperty("now_unix_ms").GetInt64();

    internal static List<SignedRecord> Parse(IEnumerable<byte[]> records)
    {
        return records.Select(r => SignedRecord.Parser.ParseFrom(r)).ToList();
    }

    [Fact]
    public void EveryCaseGivesItsVerdict()
    {
        foreach (var vector in File.Items("cases"))
        {
            var name = vector.Text("name");
            var result = RosterLoader.Load(Root(), Parse(vector.ByteList("records")), Now());
            var expect = vector.GetProperty("expect");
            CheckRejected(name, result, expect);
            CheckRoster(name, result.Roster, expect);
            CheckLeases(name, result.Roster, expect);
        }
    }

    [Fact]
    public void VerifiedRecordsGiveTheSameRosterAsSignedRecords()
    {
        foreach (var vector in File.Items("cases"))
        {
            var name = vector.Text("name");
            var records = Parse(vector.ByteList("records"));
            var plain = RosterLoader.Load(Root(), records, Now());
            var kept = Verified(records);
            var verified = RosterLoader.Load(Root(), kept.Select(k => k.Record).ToList(), Now());
            var expect = vector.GetProperty("expect");
            CheckRoster(name, verified.Roster, expect);
            CheckLeases(name, verified.Roster, expect);
            var adminKeys = records.Where(r => r.Type == RecordType.Admin)
                .Select(r => TryParse(AdminRecord.Parser, r)?.KeyId)
                .Where(k => k is not null && KeyId.TryFromBytes(k.Span, out _))
                .Select(k => { KeyId.TryFromBytes(k!.Span, out var id); return id; });
            VerifiedRecordTests.AssertSameRoster(plain, verified, adminKeys);
            foreach (var admin in verified.Roster.Admins())
            {
                Assert.True(verified.Roster.TryGetAdmin(admin, out var a) && plain.Roster.TryGetAdmin(admin, out var b) && a.Equals(b), $"{name}: admin record");
            }

            // The same rule codes for every record that verified (records dropped at verify are not loaded).
            var keptIndexes = kept.Select(k => k.Index).ToList();
            var plainRules = plain.Rejected.Where(r => keptIndexes.Contains(r.Index)).Select(r => (r.Index, r.Rule)).Order().ToList();
            var verifiedRules = verified.Rejected.Select(r => (keptIndexes[r.Index], r.Rule)).Order().ToList();
            Assert.True(plainRules.SequenceEqual(verifiedRules), $"{name}: rejected {string.Join(",", verifiedRules)} want {string.Join(",", plainRules)}");
        }
    }

    // Every record whose signature verifies under a key the case names (the root, an admin key, a node
    // identity key), as a store that verified each record at put time would hold them.
    internal static List<(int Index, VerifiedRecord Record)> Verified(List<SignedRecord> records)
    {
        var keys = new Dictionary<KeyId, IdentityPublicKey> { [Root().PublicKey.KeyId] = Root().PublicKey };
        foreach (var r in records)
        {
            var point = r.Type switch
            {
                RecordType.Admin => TryParse(AdminRecord.Parser, r)?.AdminPublicKey,
                RecordType.Node => TryParse(NodeRecord.Parser, r)?.IdentityPublicKey,
                _ => null,
            };
            if (point is not null && IdentityPublicKey.TryParse(point.Span, out var key))
            {
                keys[key.KeyId] = key;
            }
        }

        var verified = new List<(int, VerifiedRecord)>();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Signature is not null && KeyId.TryFromBytes(r.Signature.KeyId.Span, out var id)
                && keys.TryGetValue(id, out var signer) && VerifiedRecord.TryVerify(r, signer, out var v))
            {
                verified.Add((i, v));
            }
        }

        return verified;
    }

    private static T? TryParse<T>(Google.Protobuf.MessageParser<T> parser, SignedRecord r)
        where T : class, Google.Protobuf.IMessage<T>
    {
        try
        {
            return parser.ParseFrom(r.Record);
        }
        catch (Google.Protobuf.InvalidProtocolBufferException)
        {
            return null;
        }
    }

    private static void CheckRejected(string name, LoadResult result, JsonElement expect)
    {
        var want = expect.Items("rejected").Select(r => (r.GetProperty("index").GetInt32(), r.Text("rule"))).ToList();
        var got = result.Rejected.OrderBy(r => r.Index).ThenBy(r => r.Rule, StringComparer.Ordinal).Select(r => (r.Index, r.Rule)).ToList();
        Assert.True(want.SequenceEqual(got), $"{name}: rejected {string.Join(",", got)} want {string.Join(",", want)}");
    }

    private static void CheckRoster(string name, ScopeRoster roster, JsonElement expect)
    {
        Assert.Equal(expect.GetProperty("scope_version").GetUInt64(), roster.ScopeRecord?.Version ?? 0UL);
        Assert.Equal(expect.Items("admins").Select(a => a.GetString()), roster.Admins().Select(a => a.ToString()));
        var nodes = roster.Nodes().Select(n => (n.Record.NodeId, n.KeyId.ToString()));
        Assert.Equal(expect.Items("nodes").Select(n => (n.Text("node_id"), n.Text("key_id"))), nodes);
        Assert.Equal(expect.Items("hubs").Select(h => h.GetString()), roster.Hubs().Select(h => h.Record.NodeId));
        var revoked = roster.Revocations().Select(r => Convert.ToHexStringLower(r.KeyId.Span));
        Assert.Equal(expect.Items("revoked").Select(r => r.GetString()), revoked);
        var wantRevocations = expect.Items("revocation_records")
            .Select(r => (r.Text("key_id"), r.Text("node_id"), r.Text("nats_user"), r.Text("mailbox")));
        var gotRevocations = roster.Revocations()
            .Select(r => (Convert.ToHexStringLower(r.KeyId.Span), r.NodeId, r.NatsUser, r.Mailbox));
        Assert.Equal(wantRevocations, gotRevocations);
        var wantEpochs = expect.GetProperty("current_epoch_keys").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var gotEpochs = roster.Nodes()
            .Where(n => roster.TryGetCurrentEpochKey(n.Record.NodeId, out _))
            .ToDictionary(n => n.Record.NodeId, n => roster.TryGetCurrentEpochKey(n.Record.NodeId, out var k) ? k.EpochKeyId.ToString() : string.Empty);
        Assert.True(wantEpochs.OrderBy(p => p.Key).SequenceEqual(gotEpochs.OrderBy(p => p.Key)), $"{name}: current epoch keys");
        var wantClaims = expect.Items("claims")
            .Select(c => new HostClaim(c.Text("host_node"), c.Text("scheduler_role"), c.GetProperty("epoch").GetUInt64(), c.Flag("conflict")));
        Assert.Equal(wantClaims, roster.Claims());
        Assert.All(roster.Claims(), c => Assert.True(roster.TryGetClaim(c.HostNode, out var one) && one == c, name));
    }

    private static void CheckLeases(string name, ScopeRoster roster, JsonElement expect)
    {
        if (!expect.TryGetProperty("leases", out var leases))
        {
            return;
        }

        foreach (var lease in leases.EnumerateArray())
        {
            var record = SignedRecord.Parser.ParseFrom(lease.Bytes("record"));
            Assert.True(roster.TryVerifyLease(record, out _) == lease.Flag("valid"), $"{name}: lease");
        }
    }
}
