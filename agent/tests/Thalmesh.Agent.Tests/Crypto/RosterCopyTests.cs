using System.Threading.Channels;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// The roster copy (contracts 1.5): only verified records are stored, the newer record of a key wins, it survives a
/// restart; and the sync turns a new epoch key into a sign of life and a revocation into dropped mail.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterCopyTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly MemoryKvBucket bucket = new("ROSTER_scope-a");
    private readonly RosterCopy copy;

    public RosterCopyTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, Now);
        copy = NewCopy();
    }

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public void Dispose() => scope.Dispose();

    [Fact]
    public async Task VerifiedRecordsAreStored_AForgedOneIsNot()
    {
        Assert.Equal(scope.Records.Count, await copy.OfferAsync(RealScope.Scope, scope.Records));
        var forged = EpochRotation.Record(IdentityPrivateKey.Generate(), RealScope.Scope, "node-b", EpochKeyPair.Generate(Now));
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, [forged]));
        Assert.Equal(scope.Records.Count, copy.Records(RealScope.Scope).Count);
        Assert.Equal(0, await copy.OfferAsync(RealScope.Scope, scope.Records));
    }

    [Fact]
    public async Task EpochRecords_AreAllKept_TheLoaderPicksTheNewest_OnlyEightPerNodeStay()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var newer = scope.NewEpochRecord("node-b", Now + 1000);
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [newer]));
        Assert.Equal(1, await copy.OfferAsync(RealScope.Scope, [scope.NewEpochRecord("node-b", Now - 5000)]));
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        rosters.Reload(RealScope.Scope);
        Assert.True(rosters.Verified(RealScope.Scope)!.TryGetCurrentEpochKey("node-b", out var current));
        Assert.Equal(EpochKeyRecord.Parser.ParseFrom(newer.Record).EpochKeyId.ToByteArray(), current.EpochKeyId.Span.ToArray());

        for (var i = 0; i < 10; i++)
        {
            await copy.OfferAsync(RealScope.Scope, [scope.NewEpochRecord("node-b", Now - 10_000 - i)]);
        }

        Assert.Equal(RosterRecordKey.EpochsKept, copy.Records(RealScope.Scope).Count(r => r.Type == RecordType.EpochKey && EpochKeyRecord.Parser.ParseFrom(r.Record).NodeId == "node-b"));
        Assert.Contains(newer, copy.Records(RealScope.Scope));
    }

    [Fact]
    public async Task TheCopy_SurvivesARestart()
    {
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var again = NewCopy();
        await again.LoadAsync();
        Assert.Equal(copy.Records(RealScope.Scope).Count, again.Records(RealScope.Scope).Count);
        Assert.Equal(0, await again.OfferAsync(RealScope.Scope, scope.Records));
    }

    [Fact]
    public async Task Sync_ANewEpochKeyIsASignOfLife_ARevocationDropsMail()
    {
        var hub = new FakeHub(scope.Records);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        var events = new RecordingEvents();
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);
        Assert.NotNull(rosters.For(RealScope.Scope)!.Node("node-b"));
        Assert.Empty(events.Lines);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watch = sync.WatchAsync(cts.Token);
        await hub.Watch.Writer.WriteAsync(scope.NewEpochRecord("node-b", Now + 1000));
        await hub.Watch.Writer.WriteAsync(scope.RevocationOf("node-b"));
        hub.Watch.Writer.Complete();
        await watch;

        Assert.Equal(["sign of life node-b", "removed node-b"], events.Lines);
        Assert.Null(rosters.For(RealScope.Scope)!.Node("node-b"));
    }

    [Fact]
    public async Task Sync_ANodeLeavingByAConflictingClaim_KeepsItsMail()
    {
        var hub = new FakeHub(scope.Records);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        var events = new RecordingEvents();
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watch = sync.WatchAsync(cts.Token);
        await hub.Watch.Writer.WriteAsync(scope.ClaimFor("node-x", "mbx0000000000b"));
        hub.Watch.Writer.Complete();
        await watch;

        Assert.Null(rosters.For(RealScope.Scope)!.Node("node-b"));
        Assert.DoesNotContain("removed node-b", events.Lines);
    }

    [Fact]
    public async Task Sync_ANodeRevokedAfterItLeftByAConflict_IsSwept()
    {
        var hub = new FakeHub(scope.Records);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        var events = new RecordingEvents();
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watch = sync.WatchAsync(cts.Token);
        await hub.Watch.Writer.WriteAsync(scope.ClaimFor("node-x", "mbx0000000000b"));
        await hub.Watch.Writer.WriteAsync(scope.Revocation("root", scope.IdentityOf("node-b"), "node-b"));
        hub.Watch.Writer.Complete();
        await watch;

        Assert.Equal(["removed node-b"], events.Lines);
    }

    [Fact]
    public async Task Sync_ARevocationFromBeforeTheStart_IsSweptOnTheFirstLoad()
    {
        await copy.OfferAsync(RealScope.Scope, [.. scope.Records, scope.Revocation("root", scope.IdentityOf("node-b"), "node-b")]);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
        rosters.ReloadAll();
        var events = new RecordingEvents();
        var sync = new RosterSync(RealScope.Scope, new FakeHub([]), copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        Assert.Equal(["removed node-b"], events.Lines);
    }

    private RosterCopy NewCopy() => new(
        new Dictionary<string, Thalmesh.Identity.Roster.RootKey> { [RealScope.Scope] = scope.Root },
        new Dictionary<string, IKvBucket> { [RealScope.Scope] = bucket },
        clock);

    private sealed class FakeHub(IReadOnlyList<SignedRecord> records) : IHubRoster
    {
        public Channel<SignedRecord> Watch { get; } = Channel.CreateUnbounded<SignedRecord>();

        public List<SignedRecord> Put { get; } = [];

        public async IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield return [.. records];
        }

        public Task PutAsync(SignedRecord record, CancellationToken ct)
        {
            Put.Add(record);
            return Task.CompletedTask;
        }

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
