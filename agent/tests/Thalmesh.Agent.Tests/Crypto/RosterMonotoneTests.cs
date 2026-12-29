using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// Regressions from the security review's probes (contracts 3.3, monotone storage): a reissued revocation is kept,
/// a self-asserted enrolled_at cannot shadow a later re-signing, concurrent reloads cannot bring back an older
/// roster, and the end state does not depend on the order records arrive in.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterMonotoneTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;

    public RosterMonotoneTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, Now);
    }

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public void Dispose() => scope.Dispose();

    // Probe: "root reissue stored=0; node-b back=True".
    [Fact]
    public async Task ARootReissuedRevocation_IsKept_AndTheNodeStaysOutAfterItsAdminIsRevoked()
    {
        var (copy, rosters) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Revocation("a", scope.IdentityOf("node-b"), "node-b")]));
        // Stored; node-b's own epoch record goes with it (its key now has a root revocation).
        Assert.True(await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-b"), "node-b")]) >= 1);
        // Stored, and everything admin a signed purged with it (a root revocation is permanent).
        Assert.True(await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.AdminA, string.Empty)]) > 1);
        rosters.Reload(RealScope.Scope);

        Assert.False(rosters.Verified(RealScope.Scope)!.TryGetNode("node-b", out _));
    }

    // Probe: "re-signed stored=0; node-b present=False".
    [Fact]
    public async Task AFarFutureEnrolment_CannotShadowARecordReSignedByAnotherAdmin()
    {
        var (copy, rosters) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        await copy.OfferAsync(RealScope.Scope, [scope.NodeRecordBy("a", "node-b", long.MaxValue / 2)]);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.AdminA, string.Empty)]);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.NodeRecordBy("b", "node-b", Now - 500)]));
        rosters.Reload(RealScope.Scope);

        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetNode("node-b", out _));
    }

    // Probe: a reload that read the source earlier finished last and brought a revoked node back.
    [Fact]
    public async Task AnOlderReloadCannotFinishAfterANewerOne()
    {
        var revoked = scope.Records.Append(scope.Revocation("root", scope.IdentityOf("node-b"), "node-b")).ToList();
        var source = new SteppedSource(scope.Records, revoked);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], source, clock);

        var first = Task.Run(() => rosters.Reload(RealScope.Scope));
        source.FirstReadStarted.Wait(TimeSpan.FromSeconds(10));
        var second = Task.Run(() => rosters.Reload(RealScope.Scope));
        await Task.Delay(200);
        source.ReleaseFirstRead.Set();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(rosters.Verified(RealScope.Scope)!.TryGetNode("node-b", out _));
    }

    [Fact]
    public async Task TheEndStateDoesNotDependOnTheOrder()
    {
        var all = scope.Records.Concat([
            scope.Revocation("a", scope.IdentityOf("node-b"), "node-b"),
            scope.Revocation("root", scope.IdentityOf("node-b"), "node-b"),
            scope.NodeRecordBy("b", "node-a", Now - 400),
            scope.Revocation("root", scope.AdminA, string.Empty),
            scope.NewEpochRecord("node-a", Now - 100),
            scope.Claim("b", "node-a", "dispatcher", 1),
            scope.Claim("b", "node-a", "other-scheduler", 1),
            scope.Claim("b", "node-a", "other-scheduler", 2),
            scope.Claim("a", "node-a", "dispatcher", 3), // goes with admin a
        ]).ToList();
        var expected = Summary(RosterLoader.Load(scope.Root, all, Now).Roster);

        Assert.EndsWith("|node-a=other-scheduler@2", expected);

        var random = new Random(4);
        for (var round = 0; round < 20; round++)
        {
            var (copy, rosters) = Fresh();
            var order = all.OrderBy(_ => random.Next()).ToList();
            while (await OfferEachAsync(copy, order) > 0)
            {
            }

            rosters.Reload(RealScope.Scope);
            Assert.Equal(expected, Summary(rosters.Verified(RealScope.Scope)!));
        }
    }

    [Fact]
    public async Task ARecordSignedByNoKnownKey_IsNotStored()
    {
        var (copy, _) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var stranger = Thalmesh.Identity.Keys.IdentityPrivateKey.Generate();
        var forged = RosterRecords.Sign(stranger, RecordType.Revocation, new RevocationRecord { Scope = RealScope.Scope, KeyId = ByteString.CopyFrom(scope.IdentityOf("node-a").Span), NodeId = "node-a" });
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [forged]));
    }

    [Fact]
    public async Task OnlyAnAdminMakesTheCopyKeepAClaim()
    {
        var (copy, rosters) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.Claim("root", "node-a", "dispatcher", 1), scope.Claim("node-a", "node-a", "dispatcher", 1)]));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "node-a", "dispatcher", 1)]));
        rosters.Reload(RealScope.Scope);

        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetClaim("node-a", out var claim));
        Assert.Equal("dispatcher", claim.SchedulerRole);

        // A higher epoch replaces it, a lower one changes nothing, and a root revocation of the admin purges it.
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "node-a", "dispatcher", 3)]));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "node-a", "dispatcher", 2)]));
        var kept = Assert.Single(copy.Records(RealScope.Scope), r => r.Type == RecordType.SchedulerClaim);
        Assert.Equal(3UL, SchedulerClaim.Parser.ParseFrom(kept.Record).Epoch);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.AdminA, string.Empty)]);
        Assert.DoesNotContain(copy.Records(RealScope.Scope), r => r.Type == RecordType.SchedulerClaim);
    }

    // The algorithm is not covered by the signature, and the protobuf parser accepts a string that is not UTF-8:
    // evaluation refuses both, so neither may take the place of a claim that counts or keep the genuine one out.
    [Fact]
    public async Task AClaimThatEvaluationRefusesReplacesNothing()
    {
        var (copy, rosters) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "node-a", "dispatcher", 1)]));
        var genuine = scope.Claim("a", "node-a", "dispatcher", 2);
        var tampered = genuine.Clone();
        tampered.Signature.Algorithm = SignatureAlgorithm.Unspecified;
        var notUtf8 = scope.RawClaim("a", [0x1a, 0x01, 0xff, .. genuine.Record.ToByteArray()]);

        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [tampered, notUtf8]));
        rosters.Reload(RealScope.Scope);
        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetClaim("node-a", out var claim));
        Assert.Equal(1UL, claim.Epoch);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [genuine]));
    }

    [Fact]
    public async Task TheClaimCapCountsSlotsNotChanges()
    {
        var (copy, _) = Fresh();
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var claims = Enumerable.Range(0, SignerCap.PerType).Select(i => scope.Claim("a", "host-" + i, "dispatcher", 1)).ToList();
        Assert.Equal(SignerCap.PerType, await copy.OfferAsync(RealScope.Scope, claims));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "host-over", "dispatcher", 1)]));
        Assert.Equal(1, copy.SignerCapRefusals);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "host-0", "dispatcher", 2)]));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "host-0", "dispatcher", 3)]));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scope.Claim("a", "host-over", "dispatcher", 1)])); // no place came free
    }

    private static async Task<int> OfferEachAsync(RosterCopy copy, IEnumerable<SignedRecord> records)
    {
        var stored = 0;
        foreach (var record in records)
        {
            stored += await copy.OfferAsync(RealScope.Scope, [record]);
        }

        return stored;
    }

    private static string Summary(ScopeRoster roster) => string.Join(";", roster.Nodes()
        .OrderBy(n => n.Record.NodeId, StringComparer.Ordinal)
        .Select(n => n.Record.NodeId + "=" + n.KeyId + "/" + (roster.TryGetCurrentEpochKey(n.Record.NodeId, out var k) ? k.EpochKeyId.ToString() : "-")))
        + "|" + string.Join(";", roster.Claims().Select(c => c.HostNode + "=" + c.SchedulerRole + "@" + c.Epoch));

    private (RosterCopy Copy, IdentityRosters Rosters) Fresh()
    {
        var copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = new MemoryKvBucket("ROSTER") }, clock);
        return (copy, new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock));
    }

    // Returns old records on the first read (after the test releases it) and new ones afterwards.
    private sealed class SteppedSource(IReadOnlyList<SignedRecord> old, IReadOnlyList<SignedRecord> fresh) : IRosterSource
    {
        private int reads;

        public ManualResetEventSlim FirstReadStarted { get; } = new();

        public ManualResetEventSlim ReleaseFirstRead { get; } = new();

        public IReadOnlyList<SignedRecord> Records(string s)
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                FirstReadStarted.Set();
                ReleaseFirstRead.Wait(TimeSpan.FromSeconds(10));
                return old;
            }

            return fresh;
        }
    }
}
