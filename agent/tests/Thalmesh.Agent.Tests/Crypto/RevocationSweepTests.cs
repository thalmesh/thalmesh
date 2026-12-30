using System.Threading.Channels;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// Mail drop on revocation keyed by identity key (contracts 1.8, 3.3), revocations kept per record, and a full get
/// stored chunk by chunk.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RevocationSweepTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly RosterCopy copy;
    private readonly IdentityRosters rosters;
    private readonly Events events = new();

    public RevocationSweepTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, clock.GetUtcNow().ToUnixTimeMilliseconds());
        copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = new MemoryKvBucket("ROSTER") }, clock);
        rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
    }

    public void Dispose() => scope.Dispose();

    [Fact]
    public async Task AReEnrolledNodeWhoseNewKeyIsRevoked_IsSweptAgain()
    {
        var hub = new Hub([scope.Records]);
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        var reEnrolment = scope.ClaimFor("node-b", "mbx0000000000b", long.MaxValue / 4);
        var newKey = IdentityPublicKey.TryParse(NodeRecord.Parser.ParseFrom(reEnrolment.Record).IdentityPublicKey.Span, out var k) ? k.KeyId : throw new InvalidOperationException();
        await ApplyAsync(sync, hub, scope.Revocation("root", scope.IdentityOf("node-b"), "node-b"), reEnrolment, scope.Revocation("a", newKey, "node-b"));

        Assert.Equal(["removed node-b", "removed node-b"], events.Lines);
        Assert.Contains("node-b", events.LastRevoked);
    }

    [Fact]
    public async Task ARevocationOfAnUnknownKeyNamingANode_DoesNotDropItsMail()
    {
        var hub = new Hub([scope.Records]);
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        await ApplyAsync(sync, hub, scope.Revocation("a", IdentityPrivateKey.Generate().PublicKey.KeyId, "node-b"));

        Assert.Empty(events.Lines);
        Assert.DoesNotContain("node-b", events.LastRevoked);
    }

    // What decides whether filed mail of a missing sender waits or is dropped (contracts 2.5).
    [Theory]
    [InlineData("node", true)]
    [InlineData("admin", false)]
    [InlineData("conflict", false)]
    public async Task AMissingNodesKey_IsRevokedOnlyByARevocationOfThatKey(string why, bool revoked)
    {
        var extra = why switch
        {
            "node" => scope.Revocation("a", scope.IdentityOf("node-b"), "node-b"),
            "admin" => scope.Revocation("root", scope.AdminA, string.Empty),
            _ => scope.ClaimFor("node-c", "mbx0000000000b"),
        };
        await copy.OfferAsync(RealScope.Scope, [.. scope.Records, extra]);
        rosters.Reload(RealScope.Scope);

        var roster = rosters.For(RealScope.Scope)!;
        Assert.Null(roster.Node("node-b"));
        Assert.Equal(revoked, roster.IsRevoked(scope.IdentityOf("node-b").ToString()));
        Assert.True(roster.IsRevoked("not a key id"));
    }

    [Fact]
    public async Task ACorrectedReIssue_IsStoredBesideAFirstRevocationThatDoesNotCount()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Revocation("a", scope.IdentityOf("node-b"), "node-a")]));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.Revocation("a", scope.IdentityOf("node-b"), "node-b")]));
        rosters.Reload(RealScope.Scope);

        Assert.True(rosters.Verified(RealScope.Scope)!.IsRevoked(scope.IdentityOf("node-b")));
    }

    [Fact]
    public async Task AFullGet_StoresEachChunkAsItArrives_EvenWhenALaterOneFails()
    {
        var hub = new Hub([.. scope.Records.Select(r => (IReadOnlyList<SignedRecord>)[r])], failAfter: true);
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);

        await Assert.ThrowsAsync<InvalidDataException>(() => sync.RefreshAsync(CancellationToken.None));

        Assert.Equal(scope.Records.Count, copy.Records(RealScope.Scope).Count);
    }

    [Fact]
    public async Task AdminSignedScopeAndAdminRecords_AreNotStored()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var b = scope.AdminBKey;
        var scopeRecord = RosterRecords.Sign(b, RecordType.Scope, new ScopeRecord { Scope = RealScope.Scope, RootPublicKey = ByteString.CopyFrom(b.PublicKey.ToBytes()), Version = 99 });
        var adminRecord = RosterRecords.Sign(b, RecordType.Admin, new AdminRecord { Scope = RealScope.Scope, AdminPublicKey = ByteString.CopyFrom(IdentityPrivateKey.Generate().PublicKey.ToBytes()) });

        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [scopeRecord, adminRecord]));
    }

    // Two NodeRecords for one node with the same enrolled_at are a conflict (the node is not valid); which one is the
    // latest is decided by key, so the outcome does not depend on the order they arrive in.
    [Fact]
    public async Task AnEnrolmentTie_IsDecidedTheSameWhateverTheOrder()
    {
        var twin = scope.ClaimFor("node-b", "mbx000000000zz", clock.GetUtcNow().ToUnixTimeMilliseconds() - 1000);
        var revocation = scope.Revocation("a", scope.IdentityOf("node-b"), "node-b");
        var outcomes = new List<string>();
        foreach (var order in new[] { new[] { twin, revocation }, [revocation, twin] })
        {
            var freshCopy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = new MemoryKvBucket("ROSTER") }, clock);
            var freshEvents = new Events();
            var sync = new RosterSync(RealScope.Scope, new Hub([scope.Records, order]), freshCopy, new IdentityRosters([new RosterScope(scope.Root, "node-a")], freshCopy, clock), freshEvents);
            await sync.RefreshAsync(CancellationToken.None);
            outcomes.Add(string.Join(",", freshEvents.LastRevoked.Order(StringComparer.Ordinal)) + "|" + string.Join(",", freshEvents.Lines));
        }

        Assert.Equal(outcomes[0], outcomes[1]);
    }

    private static async Task ApplyAsync(RosterSync sync, Hub hub, params SignedRecord[] records)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watch = sync.WatchAsync(cts.Token);
        foreach (var record in records)
        {
            await hub.Watch.Writer.WriteAsync(record);
        }

        hub.Watch.Writer.Complete();
        await watch;
    }

    private sealed class Hub(IReadOnlyList<IReadOnlyList<SignedRecord>> chunks, bool failAfter = false) : IHubRoster
    {
        public Channel<SignedRecord> Watch { get; } = Channel.CreateUnbounded<SignedRecord>();

        public async IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            if (failAfter)
            {
                throw new InvalidDataException("roster get revision did not advance");
            }
        }

        public Task PutAsync(SignedRecord record, CancellationToken ct) => Task.CompletedTask;

        public IAsyncEnumerable<SignedRecord> WatchAsync(CancellationToken ct) => Watch.Reader.ReadAllAsync(ct);
    }

    private sealed class Events : IRosterEvents
    {
        public List<string> Lines { get; } = [];

        public IReadOnlySet<string> LastRevoked { get; private set; } = new HashSet<string>();

        public Task SignOfLifeAsync(string scope, string node) => Task.CompletedTask;

        public Task RemovedAsync(string scope, string node)
        {
            Lines.Add("removed " + node);
            return Task.CompletedTask;
        }

        public Task RevokedNowAsync(string scope, IReadOnlySet<string> nodes)
        {
            LastRevoked = nodes;
            return Task.CompletedTask;
        }
    }
}
