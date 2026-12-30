using System.Collections.Concurrent;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Service;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Hub.Tests.Records;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// The hub-to-hub path on a real nats-server: the second hub of the scope reaches this hub over wss with its peer
/// user, pinned to the scope's CA, reads the hub-role lease and puts its own; the peer user may do nothing else.
/// Fails when nats-server is missing.
/// </summary>
public sealed class PeerPathTests
{
    private const string Peer = "hub-w";

    [Fact]
    public async Task TheHubLeaseTravelsOverWssPinnedToTheScopesCa()
    {
        using var ca = new TestCa();
        using var stranger = new TestCa();
        await using var f = await ApiFixture.StartAsync(secondHub: true, tls: ca);
        var s = f.Scope;
        var peer = TestKey.Create();
        var auth = NatsAuthOpts.Default with { NKey = peer.Public, Seed = peer.Seed };
        WithPeer(s, peer, [s.WebSocketUrl]);
        await using (var before = Leases(f, auth, new PinnedCa(ca.CaFile)))
        {
            Assert.DoesNotContain(LoopbackScope.HubNode, (await before.GetAsync()).Reachable); // not rendered yet
        }

        await RenderAndReloadAsync(s);
        await using var peers = Leases(f, auth, new PinnedCa(ca.CaFile));
        var first = await peers.GetAsync();
        Assert.Contains(LoopbackScope.HubNode, first.Reachable);
        Assert.Empty(first.Views);
        var lease = f.Records.Lease(HubLeaseLoop.Role, Peer, 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.Equal(new PutTally(2, 2), await peers.PutAsync(lease)); // this hub's own server and the peer
        Assert.Contains(new LeaseView(Peer, 1, Messaging.V1.LeaseRecord.Parser.ParseFrom(lease.Record).RenewedAtUnixMs), (await peers.GetAsync()).Views);

        await using var wrongCa = Leases(f, auth, new PinnedCa(stranger.CaFile));
        Assert.DoesNotContain(LoopbackScope.HubNode, (await wrongCa.GetAsync()).Reachable);
    }

    [Fact]
    public async Task ARoleLeaseIsForwardedToTheDecidingHubOverWssAndMarkedAsForwarded()
    {
        using var ca = new TestCa();
        await using var f = await ApiFixture.StartAsync(secondHub: true, tls: ca);
        var s = f.Scope;
        var peer = TestKey.Create();
        var auth = NatsAuthOpts.Default with { NKey = peer.Public, Seed = peer.Seed };
        WithPeer(s, peer, [s.WebSocketUrl]);
        await RenderAndReloadAsync(s);
        await using var links = new PeerLinks(Peer, s.Service, () => s.Roster, auth, new PinnedCa(ca.CaFile).Validate);
        var merged = new ConcurrentQueue<Messaging.V1.SignedRecord>();
        RoleLeaseShare Share(IPeerRequests hubs) => new(LoopbackScope.Scope, hubs, () => f.Roster.Published, _ => true, Merge, f.Clock, _ => { });
        Task<bool> Merge(Messaging.V1.SignedRecord r, CancellationToken ct)
        {
            merged.Enqueue(r);
            return Task.FromResult(true);
        }

        var second = Share(links);
        await second.RefreshAsync();
        var lease = f.Records.Lease("assistant", "node-n", 1, f.Clock.GetUtcNow().ToUnixTimeMilliseconds());
        var answer = await second.DecideElsewhereAsync(lease, "assistant", forwarded: false, CancellationToken.None);
        Assert.True(answer is { Ok: true }, $"{answer}");
        Assert.Equal(lease, Assert.Single(merged)); // read back from the hub that decided

        // The first hub now believes that another one decides: it sees that the put was forwarded and does not pass it on.
        await using var other = new FakePeers();
        other.Answers("hub-0", _ => []);
        f.Server.Share = Share(new Before(other));
        await f.Server.Share.RefreshAsync();
        answer = await second.DecideElsewhereAsync(lease, "assistant", forwarded: false, CancellationToken.None);
        Assert.Equal("hub-p: hub-0 decides, not this hub; try again", answer?.Reason);
    }

    [Fact]
    public async Task OnlyWssUrlsAreDialledEveryOneIsTriedAndAnUnreachablePeerIsJustAbsent()
    {
        using var ca = new TestCa();
        await using var f = await ApiFixture.StartAsync(secondHub: true, tls: ca);
        var s = f.Scope;
        var peer = TestKey.Create();
        var auth = NatsAuthOpts.Default with { NKey = peer.Public, Seed = peer.Seed };
        var dead = "wss://" + NatsServerProcess.FreeAddress();
        WithPeer(s, peer, [dead, s.WebSocketUrl]);
        await RenderAndReloadAsync(s);
        await using var peers = Leases(f, auth, new PinnedCa(ca.CaFile));
        Assert.Contains(LoopbackScope.HubNode, (await peers.GetAsync()).Reachable); // the dead first URL is passed over

        WithPeer(s, peer, [dead, s.WebSocketUrl.Replace("wss://", "ws://", StringComparison.Ordinal)]);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.DoesNotContain(LoopbackScope.HubNode, (await peers.GetAsync()).Reachable);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"an unreachable peer took {sw.Elapsed}");
    }

    [Fact]
    public async Task APeerUserMayCallTheHubApiAndNothingElse()
    {
        await using var f = await ApiFixture.StartAsync(secondHub: true);
        var s = f.Scope;
        var peer = TestKey.Create();
        WithPeer(s, peer, [s.WebSocketUrl]);
        await RenderAndReloadAsync(s);
        await using var ws = new NatsConnection(peer.Opts(s.WebSocketUrl, "_INBOX_" + Peer));
        var errors = new ConcurrentQueue<string>();
        ws.ServerError += (_, e) =>
        {
            errors.Enqueue(e.Error);
            return ValueTask.CompletedTask;
        };
        await ws.ConnectAsync();
        foreach (var subject in new[] { "$JS.API.STREAM.INFO.MAIL", "$JS.API.INFO", $"$JS.API.CONSUMER.MSG.NEXT.MAIL.mb-{s.Mailboxes[LoopbackScope.HubNode]}" })
        {
            await ws.PublishAsync(subject, "x"u8.ToArray(), replyTo: $"_INBOX_{Peer}.x");
        }

        await using var sub = await ws.SubscribeCoreAsync<byte[]>($"_INBOX_{LoopbackScope.HubNode}.>");
        await ws.PingAsync();
        await WaitAsync(() => errors.Count >= 4);
        Assert.Contains(errors, e => e.Contains("Permissions Violation for Publish to \"$JS.API.STREAM.INFO.MAIL\"", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Permissions Violation for Publish to \"$JS.API.INFO\"", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Permissions Violation for Publish to \"$JS.API.CONSUMER.MSG.NEXT.MAIL", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Permissions Violation for Subscription to", StringComparison.Ordinal));

        await using var standard = new NatsConnection(peer.Opts("nats://" + s.Settings.Listen));
        var e1 = await Assert.ThrowsAnyAsync<NatsException>(async () => await standard.ConnectAsync());
        Assert.Contains("Authorization Violation", e1.ToString(), StringComparison.Ordinal);
        var e2 = await Assert.ThrowsAsync<IOException>(async () => await RawLeafClient.ConnectAsync(s.Settings.LeafListen, peer, "peer"));
        Assert.Contains("Authorization Violation", e2.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARemovedPeerUserLosesItsWebSocketAtTheReload()
    {
        await using var f = await ApiFixture.StartAsync(secondHub: true);
        var s = f.Scope;
        var peer = TestKey.Create();
        WithPeer(s, peer, [s.WebSocketUrl]);
        await RenderAndReloadAsync(s);
        await using var ws = new NatsConnection(peer.Opts(s.WebSocketUrl, "_INBOX_" + Peer));
        var closed = 0;
        ws.ConnectionDisconnected += (_, _) =>
        {
            Interlocked.Increment(ref closed);
            return ValueTask.CompletedTask;
        };
        await ws.ConnectAsync();
        Assert.Equal(NatsConnectionState.Open, ws.ConnectionState);

        WithPeer(s, null, [s.WebSocketUrl]);
        await RenderAndReloadAsync(s);
        await WaitAsync(() => Volatile.Read(ref closed) > 0);
        Assert.True(Volatile.Read(ref closed) > 0, "the removed peer user kept its WebSocket connection");
        await using var again = new NatsConnection(peer.Opts(s.WebSocketUrl, "_INBOX_" + Peer));
        var refused = await Assert.ThrowsAnyAsync<NatsException>(async () => await again.ConnectAsync());
        Assert.Contains("Authorization Violation", refused.ToString(), StringComparison.Ordinal);
    }

    private static LeaseClient Leases(ApiFixture f, NatsAuthOpts auth, PinnedCa ca)
    {
        var links = new PeerLinks(Peer, f.Scope.Service, () => f.Scope.Roster, auth, ca.Validate);
        return new LeaseClient(new WssPeerLeases(LoopbackScope.Scope, links, () => f.Roster.Published, f.Verifier), links);
    }

    private static void WithPeer(LoopbackScope s, TestKey? peer, List<string> hubUrls) => s.Roster = s.Roster with
    {
        Hubs = [LoopbackScope.HubNode, Peer],
        Nodes = s.Roster.Nodes.Select(n => n.Id switch
        {
            LoopbackScope.HubNode => n with { AppUrls = hubUrls },
            Peer => n with { PeerNatsUser = peer?.Public },
            _ => n,
        }).ToList(),
    };

    private static async Task RenderAndReloadAsync(LoopbackScope s)
    {
        await File.WriteAllTextAsync(s.HubConfPath, s.Render());
        await new SignalReloader(s.Bin, () => s.Hub.Pid).ReloadAsync();
        await Task.Delay(500);
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    // A put that waits for a hub that does not answer must not hold up the hub role's own puts.
    [Fact]
    public async Task ASharedPutThatWaitsDoesNotHoldUpTheHubRole()
    {
        await using var f = await ApiFixture.StartAsync();
        var release = new TaskCompletionSource();
        var asked = new TaskCompletionSource();
        await using var fakes = new FakePeers();
        fakes.Answers("hub-0", _ => []);
        var slow = new Slow(new Before(fakes), asked, release.Task);
        f.Server.Share = new RoleLeaseShare(LoopbackScope.Scope, slow, () => f.Roster.Published, _ => true, f.Server.MergeLeaseAsync, f.Clock, _ => { });
        await f.Server.Share.RefreshAsync();
        var now = f.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        var waiting = ApiFixture.PutAsync(f.App, HubApi.LeasePut(LoopbackScope.Scope), f.Records.Lease("assistant", "node-n", 1, now));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var own = await ApiFixture.PutAsync(f.App, HubApi.LeasePut(LoopbackScope.Scope), f.Records.Lease(HubLeaseLoop.Role, LoopbackScope.HubNode, 1, now));
        Assert.True(own.Ok, own.Reason);
        Assert.False(waiting.IsCompleted);
        release.SetResult();
        var decided = await waiting;
        Assert.True(decided.Ok, decided.Reason); // nobody else answered, so this hub decided
    }

    [Fact]
    public async Task ALeaseThatCannotBeTakenOverDoesNotStopTheRound()
    {
        await using var f = await ApiFixture.StartAsync();
        await using var fakes = new FakePeers();
        var lease = f.Records.Lease("assistant", "node-n", 1, f.Clock.GetUtcNow().ToUnixTimeMilliseconds());
        fakes.Answers("hub-0", _ => Google.Protobuf.MessageExtensions.ToByteArray(lease));
        var tried = 0;
        Task<bool> Merge(Messaging.V1.SignedRecord r, CancellationToken ct)
        {
            tried++;
            throw new InvalidOperationException("the store failed");
        }

        var share = new RoleLeaseShare(LoopbackScope.Scope, fakes, () => f.Roster.Published, _ => true, Merge, f.Clock, _ => { });
        await share.RefreshAsync();
        Assert.Equal(1, tried);
        Assert.Null(await share.DecideElsewhereAsync(lease, "assistant", forwarded: false, CancellationToken.None)); // it can decide
    }

    // Holds every put back until it is released, and then does not answer it.
    private sealed class Slow(IPeerRequests peers, TaskCompletionSource asked, Task release) : IPeerRequests
    {
        public string Self => peers.Self;

        public List<(string Hub, List<INatsConnection> Conns)> Targets() => peers.Targets();

        public async Task<byte[]?> RequestAsync(
            List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null)
        {
            if (subject != HubApi.LeasePut(LoopbackScope.Scope))
            {
                return await peers.RequestAsync(conns, subject, data, ct, timeout, headers);
            }

            asked.TrySetResult();
            await release;
            return null;
        }
    }

    // The same peers, with this hub last in the order.
    private sealed class Before(FakePeers peers) : IPeerRequests
    {
        public string Self => peers.Self;

        public List<(string Hub, List<INatsConnection> Conns)> Targets() => [.. peers.Targets().OrderBy(t => t.Hub == Self)];

        public Task<byte[]?> RequestAsync(
            List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null) =>
            peers.RequestAsync(conns, subject, data, ct, timeout, headers);
    }
}
