using System.Threading.Channels;
using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>The fourth security review's probes of the roster sync (contracts 1.8, 3.3), kept as regression tests.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class Probe4RosterTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly RosterCopy copy;
    private readonly IdentityRosters rosters;
    private readonly Events events = new();

    public Probe4RosterTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, clock.GetUtcNow().ToUnixTimeMilliseconds());
        copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = new MemoryKvBucket("ROSTER") }, clock);
        rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, clock);
    }

    public void Dispose() => scope.Dispose();

    // P4-1: an admin revoked by another admin (rule 2) signs a NodeRecord for a VALID node naming its own (revoked)
    // key with a far-future enrolled_at. Evaluation ignores it (node-b stays valid), but the sweep picks it as the
    // node's "latest stored NodeRecord" and drops all of node-b's mail, now and for every later send.
    [Fact]
    public async Task P4_1_RevokedAdminCannotSilenceAValidNode()
    {
        var hub = new Hub([scope.Records]);
        var sync = new RosterSync(RealScope.Scope, hub, copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        var b = scope.AdminBKey;
        var request = new JoinRequest
        {
            Scope = RealScope.Scope,
            NodeId = "node-b",
            Kind = DeviceKind.Node,
            IdentityPublicKey = ByteString.CopyFrom(b.PublicKey.ToBytes()),
            NatsUser = Thalmesh.Agent.Tests.Node.TestNodeSettings.NewUser().Public,
            Mailbox = "mbx000000000zz",
            DeviceNonce = ByteString.CopyFrom(new byte[16]),
        };
        var evil = ApproverRecords.NodeRecord(b, request, new Grant([], [], [], long.MaxValue / 4));
        await ApplyAsync(sync, hub, scope.Revocation("a", scope.AdminB, string.Empty), evil);

        Assert.Contains(copy.Records(RealScope.Scope), r => r.Key() == evil.Key());
        var roster = rosters.Verified(RealScope.Scope)!;
        Assert.True(roster.IsRevoked(scope.AdminB));
        Assert.True(roster.TryGetNode("node-b", out _), "node-b must still be valid");
        Assert.DoesNotContain("node-b", events.LastRevoked);
        Assert.Empty(events.Lines);
    }

    // P4-2: a refresh that stores a revocation and then fails midway does not reload; later applies that store
    // nothing return early, so the verified roster keeps the revoked node valid until some other record arrives.
    [Fact]
    public async Task P4_2_ARefreshFailingAfterStoringARevocation_StillReloads()
    {
        var sync = new RosterSync(RealScope.Scope, new Hub([scope.Records]), copy, rosters, events);
        await sync.RefreshAsync(CancellationToken.None);

        var revocation = scope.Revocation("root", scope.IdentityOf("node-b"), "node-b");
        var failing = new RosterSync(RealScope.Scope, new Hub([[revocation]], failAfter: true), copy, rosters, events);
        await Assert.ThrowsAsync<InvalidDataException>(() => failing.RefreshAsync(CancellationToken.None));
        Assert.Contains(copy.Records(RealScope.Scope), r => r.Key() == revocation.Key());

        // A later full refresh of the same records (nothing new) does not reload either.
        await sync.RefreshAsync(CancellationToken.None);

        Assert.False(rosters.Verified(RealScope.Scope)!.TryGetNode("node-b", out _), "node-b must be out after its root revocation was stored");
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
                throw new InvalidDataException("fails midway");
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
