using System.Net.Security;
using NATS.Client.Core;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// The connections to a scope's hubs (contract 3.3): this hub through its own server (the hub service's connection),
/// every other hub over wss at its app URLs (each tried in turn, nothing but wss://) with this hub's peer user and
/// the reply prefix _INBOX_&lt;this hub's node id&gt;, checked against the scope's pinned hub CA only. Connections
/// to URLs no longer in the roster are closed.
/// </summary>
public sealed class PeerLinks : IPeerRequests, IAsyncDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);
    private readonly string self;
    private readonly INatsConnection own;
    private readonly Func<RosterSnapshot> roster;
    private readonly NatsAuthOpts peerAuth;
    private readonly RemoteCertificateValidationCallback validate;
    private readonly Action<string> log;
    private readonly Dictionary<string, NatsConnection> peers = new(StringComparer.Ordinal);
    private readonly Dictionary<NatsConnection, int> inFlight = [];
    private readonly HashSet<NatsConnection> retiring = [];
    private readonly object sync = new();

    /// <summary>Creates the links for one scope; validate pins the peers' CA (required).</summary>
    public PeerLinks(
        string self,
        INatsConnection own,
        Func<RosterSnapshot> roster,
        NatsAuthOpts peerAuth,
        RemoteCertificateValidationCallback validate,
        Action<string>? log = null)
    {
        this.self = self;
        this.own = own;
        this.roster = roster;
        this.peerAuth = peerAuth;
        this.validate = validate;
        this.log = log ?? (_ => { });
    }

    /// <summary>This hub's node id.</summary>
    public string Self => self;

    /// <summary>The scope's hubs in ScopeRecord order, each with the connections to try (this hub: its own server).</summary>
    public List<(string Hub, List<INatsConnection> Conns)> Targets()
    {
        var snap = roster();
        var targets = new List<(string, List<INatsConnection>)>();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        lock (sync)
        {
            foreach (var hub in snap.Hubs)
            {
                if (hub == self)
                {
                    targets.Add((hub, [own]));
                    continue;
                }

                var urls = (snap.Node(hub)?.AppUrls ?? []).Where(u => u.StartsWith("wss://", StringComparison.Ordinal)).ToList();
                wanted.UnionWith(urls);
                if (urls.Count > 0)
                {
                    targets.Add((hub, urls.Select(u => (INatsConnection)Peer(u)).ToList()));
                }
            }

            DropUnwanted(wanted);
        }

        return targets;
    }

    /// <summary>
    /// The first answer any of the connections gives, or null when none answers. Each try has one hard deadline, the
    /// connect timeout plus the reply timeout (#59): a connection that was open and lost its server waits for a
    /// reconnect before it publishes, and that wait has no bound of its own, so a dead hub would hold the call forever.
    /// </summary>
    public async Task<byte[]?> RequestAsync(List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null)
    {
        var reply = timeout ?? DefaultTimeout;
        var deadline = DefaultTimeout + reply;
        foreach (var conn in conns)
        {
            Enter(conn);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(deadline);
            var call = conn.RequestAsync<byte[], byte[]>(subject, data, headers: headers, replyOpts: new NatsSubOpts { Timeout = reply }, cancellationToken: attempt.Token).AsTask();
            try
            {
                // WaitAsync bounds the call even where the client does not watch the token while it waits.
                var msg = await call.WaitAsync(deadline, ct);
                return msg.Data ?? [];
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Abandon(call);
                log($"{(conn is NatsConnection n ? n.Opts.Url : "own server")}: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                Leave(conn);
            }
        }

        return null;
    }

    // A try given up at its deadline may still end later; its outcome is observed so it never surfaces as an
    // unobserved task exception.
    private static void Abandon(Task call) =>
        _ = call.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        List<NatsConnection> all;
        lock (sync)
        {
            all = [.. peers.Values];
            peers.Clear();
        }

        foreach (var c in all)
        {
            await c.DisposeAsync();
        }
    }

    // A connection to a URL no longer wanted is closed now, or once its in-flight requests are done (another loop
    // may be using it).
    private void DropUnwanted(HashSet<string> wanted)
    {
        foreach (var url in peers.Keys.Where(u => !wanted.Contains(u)).ToList())
        {
            var gone = peers[url];
            peers.Remove(url);
            if (inFlight.GetValueOrDefault(gone) > 0)
            {
                retiring.Add(gone);
            }
            else
            {
                _ = gone.DisposeAsync().AsTask();
            }
        }
    }

    private void Enter(INatsConnection conn)
    {
        if (conn is NatsConnection n)
        {
            lock (sync)
            {
                inFlight[n] = inFlight.GetValueOrDefault(n) + 1;
            }
        }
    }

    private void Leave(INatsConnection conn)
    {
        if (conn is not NatsConnection n)
        {
            return;
        }

        lock (sync)
        {
            var left = inFlight[n] - 1;
            if (left > 0)
            {
                inFlight[n] = left;
                return;
            }

            inFlight.Remove(n);
            if (!retiring.Remove(n))
            {
                return;
            }
        }

        _ = n.DisposeAsync().AsTask();
    }

    private NatsConnection Peer(string url)
    {
        if (!peers.TryGetValue(url, out var c))
        {
            c = LastingConnection.Create(PeerOpts(url), "peer " + url, log);
            peers[url] = c;
        }

        return c;
    }

    private NatsOpts PeerOpts(string url) => NatsOpts.Default with
    {
        Url = url,
        Name = $"thalmesh-hub peer {self}",
        AuthOpts = peerAuth,
        InboxPrefix = "_INBOX_" + self,
        ConnectTimeout = DefaultTimeout,
        WebSocketOpts = new NatsWebSocketOpts
        {
            ConfigureClientWebSocketOptions = (_, o, _) =>
            {
                o.RemoteCertificateValidationCallback = validate;
                return ValueTask.CompletedTask;
            },
        },
    };
}
