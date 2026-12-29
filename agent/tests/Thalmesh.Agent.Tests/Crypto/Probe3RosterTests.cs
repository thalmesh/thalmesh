using System.Threading.Channels;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>The third security review's probes of the roster copy (contracts 3.3, 1.8), kept as regression tests.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class Probe3RosterTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly MemoryKvBucket bucket = new("ROSTER_scope-a");
    private readonly RosterCopy copy;

    public Probe3RosterTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, Now);
        copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket }, clock);
    }

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public void Dispose() => scope.Dispose();

    private IdentityPrivateKey AdminBKey() => scope.AdminBKey;

    // P5: an admin key (here: one an admin revoked, which keeps its storage rights) signs ScopeRecords and
    // AdminRecords; RecordCheck accepts them from any admin, SignerCap does not count them: unbounded growth.
    [Fact]
    public async Task P5_AdminSignedScopeAndAdminRecords_AreNotCapped()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("a", scope.AdminB, string.Empty)]);
        var b = AdminBKey();
        var junk = Enumerable.Range(0, SignerCap.PerType + 100)
            .Select(i => RosterRecords.Sign(b, RecordType.Scope, new ScopeRecord { Scope = RealScope.Scope, RootPublicKey = ByteString.CopyFrom(b.PublicKey.ToBytes()), Hubs = { "h1" }, Version = (ulong)(i + 10) }))
            .ToList();
        var stored = await copy.OfferAsync(RealScope.Scope, junk);
        Assert.True(stored <= SignerCap.PerType, "admin-signed ScopeRecords stored: " + stored);
    }

    // P6: a counted revocation names node-b's node_id for a key no NodeRecord carries (V4 passes: unseen key; same
    // shape as the revocation of an old key at re-enrolment). node-b then leaves by a conflicting claim only. Its
    // current identity key is not revoked, yet the sweep drops its mail.
    [Fact]
    public async Task P6_SweepDropsMailOfANodeWhoseCurrentKeyIsNotRevoked()
    {
        var hub = new FakeHub(scope.Records);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        var events = new RecordingEvents();
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watch = sync.WatchAsync(cts.Token);
        await hub.Watch.Writer.WriteAsync(scope.Revocation("a", IdentityPrivateKey.Generate().PublicKey.KeyId, "node-b"));
        await hub.Watch.Writer.WriteAsync(scope.ClaimFor("node-x", "mbx0000000000b"));
        hub.Watch.Writer.Complete();
        await watch;

        Assert.False(rosters.Verified(RealScope.Scope)!.IsRevoked(scope.IdentityOf("node-b")));
        Assert.DoesNotContain("removed node-b", events.Lines);
    }

    // P7: a root-signed revocation that evaluation does not count (V4: node_id does not match the key's NodeRecord)
    // still lands in NamedKeys.RootRevoked: node-b stays valid in evaluation, but its epoch records are purged and
    // its future ones refused, so nothing can be wrapped to it from this copy.
    [Fact]
    public async Task P7_UncountedRootRevocation_PurgesAValidNodesEpochKeys()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        await copy.OfferAsync(RealScope.Scope, [scope.Revocation("root", scope.IdentityOf("node-b"), "node-a")]);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        rosters.Reload(RealScope.Scope);
        var roster = rosters.Verified(RealScope.Scope)!;
        Assert.False(roster.IsRevoked(scope.IdentityOf("node-b")));
        Assert.True(roster.TryGetNode("node-b", out _));
        Assert.True(roster.TryGetCurrentEpochKey("node-b", out _), "valid node-b lost its epoch key to an uncounted root revocation");
    }

    private sealed class FakeHub(IReadOnlyList<SignedRecord> records) : IHubRoster
    {
        public Channel<SignedRecord> Watch { get; } = Channel.CreateUnbounded<SignedRecord>();

        public async IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield return [.. records];
        }

        public Task PutAsync(SignedRecord record, CancellationToken ct) => Task.CompletedTask;

        public IAsyncEnumerable<SignedRecord> WatchAsync(CancellationToken ct) => Watch.Reader.ReadAllAsync(ct);
    }

    private sealed class RecordingEvents : IRosterEvents
    {
        public List<string> Lines { get; } = [];

        public Task SignOfLifeAsync(string scope, string node)
        {
            Lines.Add("sign of life " + node);
            return Task.CompletedTask;
        }

        public Task RemovedAsync(string scope, string node)
        {
            Lines.Add("removed " + node);
            return Task.CompletedTask;
        }
    }
}
