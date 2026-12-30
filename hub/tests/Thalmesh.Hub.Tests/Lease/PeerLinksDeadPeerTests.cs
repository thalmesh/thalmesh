using System.Net.Security;
using NATS.Client.Core;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Roster;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// A peer whose nats-server died after the connection was open (#59): a request to it must return (null) instead of
/// waiting for a reconnect that never comes, and one dead peer must not block the look at the other hubs.
/// </summary>
public sealed class PeerLinksDeadPeerTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ARequestToAPeerWhoseServerDiedReturns()
    {
        await using var live = await StartServerAsync();
        await using var conn = await OpenAfterOneRequestAsync(live);
        await live.KillAsync();
        await WaitNotOpenAsync(conn);
        await using var links = Links();
        var call = links.RequestAsync([conn], "ping", [1], CancellationToken.None, TimeSpan.FromSeconds(1));
        var done = await Task.WhenAny(call, Task.Delay(Bound));
        Assert.True(done == call, $"RequestAsync to a peer whose server died did not return within {Bound.TotalSeconds}s");
        Assert.Null(await call);
    }

    // One dead hub costs one deadline: the connect bound (3 s) plus the reply timeout the Peers fake forces (1 s).
    // Two dead hubs asked one after the other would take 8 s; asked at once they take about 4 s.
    private static readonly TimeSpan ParallelBound = TimeSpan.FromSeconds(6.5);

    [Fact]
    public async Task DeadPeersFirstDoNotKeepTheLiveHubOutOfTheSnapshot()
    {
        await using var dead1 = await StartServerAsync();
        await using var dead2 = await StartServerAsync();
        await using var alive = await StartServerAsync();
        await using var dead1Conn = await OpenAfterOneRequestAsync(dead1);
        await using var dead2Conn = await OpenAfterOneRequestAsync(dead2);
        await using var liveConn = await OpenAfterOneRequestAsync(alive);
        await dead1.KillAsync();
        await dead2.KillAsync();
        await WaitNotOpenAsync(dead1Conn);
        await WaitNotOpenAsync(dead2Conn);
        await using var links = Links();
        var peers = new Peers(links, [("hub-dead-1", [dead1Conn]), ("hub-dead-2", [dead2Conn]), ("hub-live", [liveConn])]);
        var leases = new WssPeerLeases("scope", peers, () => throw new InvalidOperationException("no lease reply expected"), null!);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var call = leases.GetAsync();
        var done = await Task.WhenAny(call, Task.Delay(Bound));
        Assert.True(done == call, $"GetAsync did not return within {Bound.TotalSeconds}s with dead peers first");
        Assert.True(watch.Elapsed < ParallelBound, $"GetAsync took {watch.Elapsed.TotalSeconds:F1}s: the dead hubs were not asked at once");
        Assert.Contains("hub-live", (await call).Reachable);
    }

    private static PeerLinks Links() =>
        new("hub-self", null!, () => new RosterSnapshot { Scope = "scope" }, NatsAuthOpts.Default, (_, _, _, _) => true);

    private static async Task<Live> StartServerAsync()
    {
        var bin = TestData.NatsServer() ?? throw new InvalidOperationException("nats-server missing: scripts/fetch-tools.sh");
        var addr = NatsServerProcess.FreeAddress();
        var dir = Directory.CreateTempSubdirectory("dead-peer-").FullName;
        var conf = Path.Combine(dir, "nats.conf");
        await File.WriteAllTextAsync(conf, $"listen: {addr}\n");
        return new Live(await NatsServerProcess.StartAsync(bin, conf, addr), addr, dir);
    }

    // The connection reaches Open by one answered request; the responder (every subject, empty reply) lives on the same server.
    private static async Task<NatsConnection> OpenAfterOneRequestAsync(Live live)
    {
        live.StartResponder();
        var conn = new NatsConnection(new NatsOpts { Url = "nats://" + live.Addr });
        for (var i = 0; ; i++)
        {
            try
            {
                await conn.RequestAsync<byte[], byte[]>("ping", [1], replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(5) });
                break;
            }
            catch (NatsNoRespondersException) when (i < 40)
            {
                await Task.Delay(50); // the responder's subscription is not registered yet
            }
        }

        Assert.Equal(NatsConnectionState.Open, conn.ConnectionState);
        return conn;
    }

    private static async Task WaitNotOpenAsync(NatsConnection conn)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (conn.ConnectionState == NatsConnectionState.Open && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.NotEqual(NatsConnectionState.Open, conn.ConnectionState);
    }

    private sealed class Live(NatsServerProcess server, string addr, string dir) : IAsyncDisposable
    {
        private NatsConnection? responderConn;
        private bool killed;

        public string Addr => addr;

        public void StartResponder()
        {
            var c = responderConn = new NatsConnection(new NatsOpts { Url = "nats://" + addr });
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var m in c.SubscribeAsync<byte[]>(">"))
                    {
                        // ">" also sees the replies themselves; only requests are answered.
                        if (m.ReplyTo is not null)
                        {
                            await m.ReplyAsync(Array.Empty<byte>());
                        }
                    }
                }
                catch (Exception)
                {
                    // the connection is disposed at the end of the test
                }
            });
        }

        public async Task KillAsync()
        {
            killed = true;
            await server.DisposeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (responderConn is not null)
            {
                await responderConn.DisposeAsync();
            }

            if (!killed)
            {
                await server.DisposeAsync();
            }

            Directory.Delete(dir, true);
        }
    }

    private sealed class Peers(PeerLinks links, List<(string, List<INatsConnection>)> targets) : IPeerRequests
    {
        public string Self => links.Self;

        public List<(string Hub, List<INatsConnection> Conns)> Targets() => targets;

        public Task<byte[]?> RequestAsync(List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null) =>
            links.RequestAsync(conns, subject, data, ct, TimeSpan.FromSeconds(1));
    }
}
