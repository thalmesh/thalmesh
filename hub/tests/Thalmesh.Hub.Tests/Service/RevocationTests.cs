using System.Text;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Service;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Hub.Tests.Records;

namespace Thalmesh.Hub.Tests.Service;

/// <summary>
/// The revocation test of the contract, end to end: a node connected with its nkey through its own leaf server and
/// pulling its mailbox gets a RevocationRecord, submitted through roster.put. The hub service notices the ROSTER
/// change, regenerates the config, reloads the running server and, because a reload leaves leaf links alone, closes
/// the scope's leaf links. Then the revoked node's link is gone within seconds and refused on reconnect, its consumer
/// is gone and its mail purged; another node's leaf comes back within seconds and its pull resumes with nothing lost,
/// and an app over WebSocket is not disturbed at all. Fails when nats-server is missing.
/// </summary>
public sealed class RevocationTests
{
    private const string Revoked = "node-v";

    [Fact]
    public async Task ARevokedNodeIsCutOffAndOthersCarryOn()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;
        var appDisconnects = 0;
        f.App.ConnectionDisconnected += (_, _) =>
        {
            Interlocked.Increment(ref appDisconnects);
            return ValueTask.CompletedTask;
        };
        var (passes, loop) = StartLoop(f, ct);
        await passes.ReadAsync(ct);

        var (url, agentKey) = await s.StartNodeServerAsync(Revoked);
        await s.WaitLeafAsync(Revoked);
        var victim = await s.ConnectAgentAsync(url, agentKey, Revoked);
        var service = new NatsJSContext(s.Service);
        await SendAsync(service, s, Revoked, "v-1", ct);
        await PullAsync(Domain(victim), s, Revoked, "v-1", ct);
        await SendAsync(service, s, Revoked, "v-2", ct); // stays stored until the purge
        await SendAsync(service, s, "node-n", "n-0", ct); // node-n's mail from before the revocation

        var revocation = f.Records.Revocation(Revoked, s.Mailboxes[Revoked], s.Keys[Revoked].Public);
        var put = await ApiFixture.PutAsync(f.App, HubApi.RosterPut(LoopbackScope.Scope), revocation);
        Assert.True(put.Ok, put.Reason);
        ReconcileResult r;
        do
        {
            r = await passes.ReadAsync(ct);
        }
        while (!r.ConfigChanged);
        Assert.True(r.KickedLeafs >= 1, $"kicked {r.KickedLeafs} leaf links");
        Assert.Contains($"{LoopbackScope.Scope}/{MailNames.MailboxConsumer(s.Mailboxes[Revoked])}", r.RemovedConsumers);

        await AssertCutOffAsync(s, ct);
        await AssertOthersCarryOnAsync(f, service, ct);
        Assert.Equal(0, appDisconnects); // the app over WebSocket was not disturbed at all
        await cts.CancelAsync();
        await loop;
    }

    private static async Task AssertCutOffAsync(LoopbackScope s, CancellationToken ct)
    {
        // The link is gone within seconds and stays gone: the node server's reconnects are refused, and so is a fresh
        // link with the revoked nkey.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await s.WaitLeafAsync(Revoked, present: false);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"revoked leaf still up after {sw.Elapsed}");
        await Task.Delay(TimeSpan.FromSeconds(2), ct);
        await s.WaitLeafAsync(Revoked, present: false);
        var refused = await Assert.ThrowsAsync<IOException>(async () =>
            await RawLeafClient.ConnectAsync(s.Settings.LeafListen, s.Keys[Revoked], "revoked"));
        Assert.Contains("Authorization Violation", refused.Message);

        Assert.DoesNotContain(MailNames.MailboxConsumer(s.Mailboxes[Revoked]), await s.Mail.ConsumerNamesAsync(ct));
        var info = await new NatsJSContext(s.Service).GetStreamAsync(
            MailNames.Stream,
            new StreamInfoRequest { SubjectsFilter = MailNames.MailboxSubject(LoopbackScope.Scope, s.Mailboxes[Revoked]) },
            ct);
        Assert.True(info.Info.State.Subjects is null || info.Info.State.Subjects.Count == 0);
    }

    private static async Task AssertOthersCarryOnAsync(ApiFixture f, NatsJSContext service, CancellationToken ct)
    {
        var s = f.Scope;
        // node-n's leaf was closed too and comes back within seconds; its agent's connection to its own server never
        // dropped; its pull resumes and nothing is lost.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await s.WaitLeafAsync("node-n");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"node-n's leaf took {sw.Elapsed} to come back");
        Assert.Equal(NatsConnectionState.Open, f.Node.ConnectionState);
        Assert.Equal(NatsConnectionState.Open, f.App.ConnectionState);
        await SendAsync(service, s, "node-n", "n-1", ct);
        await PullAsync(Domain(f.Node), s, "node-n", "n-0", ct);
        await PullAsync(Domain(f.Node), s, "node-n", "n-1", ct);
        await SendAsync(service, s, "app-1", "a-1", ct);
        await PullAsync(new NatsJSContext(f.App), s, "app-1", "a-1", ct);
    }

    private static (System.Threading.Channels.ChannelReader<ReconcileResult> Passes, Task Loop) StartLoop(ApiFixture f, CancellationToken ct)
    {
        var s = f.Scope;
        var reconciler = new HubReconciler(
            new StoredRosterSource(new Dictionary<string, (RosterStore, IRecordVerifier)> { [LoopbackScope.Scope] = (f.Roster, f.Verifier) }),
            s.Settings,
            s.HubConfPath,
            new SignalReloader(s.Bin, () => s.Hub.Pid),
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail },
            new SysLeafKicker(s.System), new MonitorConfigLoadTime(s.Settings.Monitor!), new NatsConfigChecker(s.Bin));
        var kv = new Dictionary<string, INatsKVContext> { [LoopbackScope.Scope] = new NatsKVContext(new NatsJSContext(s.State)) };
        var loop = new HubService(reconciler, kv, _ => { }) { Debounce = TimeSpan.FromMilliseconds(50) };
        var passes = System.Threading.Channels.Channel.CreateUnbounded<ReconcileResult>();
        loop.Reconciled += r => passes.Writer.TryWrite(r);
        return (passes.Reader, loop.RunAsync(ct));
    }

    private static NatsJSContext Domain(NatsConnection c) => new(c, new NatsJSOpts(c.Opts, domain: LoopbackScope.Domain));

    private static async Task SendAsync(NatsJSContext js, LoopbackScope s, string to, string body, CancellationToken ct) =>
        (await js.PublishAsync(MailNames.MailboxSubject(LoopbackScope.Scope, s.Mailboxes[to]), Encoding.UTF8.GetBytes(body), cancellationToken: ct)).EnsureSuccess();

    private static async Task PullAsync(NatsJSContext js, LoopbackScope s, string node, string want, CancellationToken ct)
    {
        var consumer = await js.GetConsumerAsync(MailNames.Stream, MailNames.MailboxConsumer(s.Mailboxes[node]), ct);
        var msg = await consumer.NextAsync<byte[]>(cancellationToken: ct);
        Assert.NotNull(msg);
        Assert.Equal(want, Encoding.UTF8.GetString(msg!.Data!));
        await msg.AckAsync(cancellationToken: ct);
    }
}
