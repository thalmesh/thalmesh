using System.Text;
using NATS.Client.JetStream;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Roster;
using Thalmesh.Hub.Service;
using Thalmesh.Hub.Tests.Nats;
using Thalmesh.Hub.Tests.Records;
using Thalmesh.Messaging.V1;
using DeviceKind = Thalmesh.Messaging.V1.DeviceKind;

namespace Thalmesh.Hub.Tests.Service;

/// <summary>The reconciler's guarantees on a real nats-server. Fails when nats-server is missing.</summary>
public sealed class ReconcilerTests
{
    [Fact]
    public async Task ANodeThatIsOnlyInvalidForAWhileKeepsItsMail()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var reconciler = Make(f, new SignalReloader(s.Bin, () => s.Hub.Pid));
        await reconciler.ReconcileAsync();
        var mb = s.Mailboxes["node-v"];
        (await new NatsJSContext(s.Service).PublishAsync(MailNames.MailboxSubject(LoopbackScope.Scope, mb), "kept"u8.ToArray())).EnsureSuccess();

        // The admin that signed every node is revoked. The others were re-signed by another admin first; node-v's
        // new record comes later, so for a while node-v is not valid.
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.RosterPut(LoopbackScope.Scope), r);
        Assert.True((await put(f.Records.AdminRecord(admin: f.Records.Admin2))).Ok);
        foreach (var n in s.Roster.Nodes.Where(n => n.Id != "node-v"))
        {
            var kind = n.Kind == Thalmesh.Hub.Roster.DeviceKind.App ? DeviceKind.App : DeviceKind.Node;
            Assert.True((await put(f.Records.NodeRecordBy(f.Records.Admin2, n.Id, kind, n.Mailbox, n.NKey, 2, [.. n.Roles]))).Ok);
        }

        Assert.True((await put(f.Records.KeyRevocation(f.Records.Admin))).Ok);
        var r = await reconciler.ReconcileAsync();
        Assert.Contains($"{LoopbackScope.Scope}/{MailNames.MailboxConsumer(mb)}", r.RemovedConsumers);
        Assert.Equal(1UL, await CountAsync(s, mb)); // consumer gone, mail kept

        var v = s.Roster.Node("node-v")!;
        var resigned = f.Records.NodeRecordBy(f.Records.Admin2, "node-v", DeviceKind.Node, v.Mailbox, v.NKey, 1, [.. v.Roles]);
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(LoopbackScope.Scope), resigned)).Ok);
        await reconciler.ReconcileAsync();
        var consumer = await new NatsJSContext(s.Service).GetConsumerAsync(MailNames.Stream, MailNames.MailboxConsumer(mb));
        var msg = await consumer.NextAsync<byte[]>();
        Assert.Equal("kept", Encoding.UTF8.GetString(msg!.Data!));
    }

    [Fact]
    public async Task AReloadAndAKickThatEachFailOnceAreRedone()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var reload = new FlakyReloader(new SignalReloader(s.Bin, () => s.Hub.Pid));
        var kick = new FlakyKicker(new SysLeafKicker(s.System));
        var reconciler = new HubReconciler(
            Source(f), s.Settings, s.HubConfPath, reload,
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail }, kick, new MonitorConfigLoadTime(s.Settings.Monitor!), new NatsConfigChecker(s.Bin));
        await reconciler.ReconcileAsync(); // the first pass reloads and closes every leaf link once
        await s.WaitLeafAsync("node-n");
        var n = s.Roster.Node("node-n")!;
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(LoopbackScope.Scope), f.Records.Revocation("node-n", n.Mailbox, n.NKey))).Ok);

        reload.FailNext = true;
        await Assert.ThrowsAsync<IOException>(() => reconciler.ReconcileAsync());
        kick.FailNext = true;
        await Assert.ThrowsAsync<IOException>(() => reconciler.ReconcileAsync());
        Assert.Contains("node-n", await s.LeafNamesAsync()); // nothing has closed it yet
        var third = await reconciler.ReconcileAsync();
        Assert.False(third.ConfigChanged); // already loaded by the second pass
        Assert.True(third.KickedLeafs >= 1);
        await s.WaitLeafAsync("node-n", present: false);
        Assert.Equal(0, (await reconciler.ReconcileAsync()).KickedLeafs); // the kick is no longer pending
    }

    [Fact]
    public async Task WithoutTheKickARevokedLeafStaysConnected()
    {
        // The negative control: nats-server keeps a removed user's live leaf across a reload (D644).
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var reconciler = new HubReconciler(
            Source(f), s.Settings, s.HubConfPath, new SignalReloader(s.Bin, () => s.Hub.Pid),
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail }, new NoKicker(), new MonitorConfigLoadTime(s.Settings.Monitor!), new NatsConfigChecker(s.Bin));
        await reconciler.ReconcileAsync();
        var n = s.Roster.Node("node-n")!;
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(LoopbackScope.Scope), f.Records.Revocation("node-n", n.Mailbox, n.NKey))).Ok);
        Assert.True((await reconciler.ReconcileAsync()).ConfigChanged);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Contains("node-n", await s.LeafNamesAsync());
    }

    [Fact]
    public async Task AHubDroppedFromTheScopeRecordClosesTheScope()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var listed = true;
        var source = new Service.DelegateRosterSource(_ => listed ? s.Roster : s.Roster with { Hubs = ["somebody-else"] });
        var reconciler = new HubReconciler(
            source, s.Settings, s.HubConfPath, new SignalReloader(s.Bin, () => s.Hub.Pid),
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail }, new SysLeafKicker(s.System), new MonitorConfigLoadTime(s.Settings.Monitor!), new NatsConfigChecker(s.Bin));
        await reconciler.ReconcileAsync();
        await s.WaitLeafAsync("node-n");
        listed = false;
        var r = await reconciler.ReconcileAsync();
        Assert.Contains(r.Problems, p => p.Contains("closed to all users", StringComparison.Ordinal));
        var conf = await File.ReadAllTextAsync(s.HubConfPath);
        Assert.DoesNotContain(s.Keys["node-n"].Public, conf);
        Assert.DoesNotContain(s.Keys["app-1"].Public, conf);
        await s.WaitLeafAsync("node-n", present: false);
    }

    [Fact]
    public async Task AnUnusableRosterKeepsTheLastGoodOne()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var good = true;
        var source = new Service.DelegateRosterSource(_ => good ? s.Roster : s.Roster with { Nodes = [.. s.Roster.Nodes, s.Roster.Nodes[0]] });
        var reconciler = new HubReconciler(
            source, s.Settings, s.HubConfPath, new SignalReloader(s.Bin, () => s.Hub.Pid),
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail }, new SysLeafKicker(s.System), new MonitorConfigLoadTime(s.Settings.Monitor!), new NatsConfigChecker(s.Bin));
        await reconciler.ReconcileAsync();
        good = false;
        var r = await reconciler.ReconcileAsync();
        Assert.False(r.ConfigChanged);
        Assert.Single(r.Problems);
        Assert.Contains("keeping its last good roster", r.Problems[0]);
    }

    [Fact]
    public async Task AScopeWithoutAnyUsableRosterKeepsTheConfigAsItIs()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var before = await File.ReadAllTextAsync(s.HubConfPath);
        var source = new Service.DelegateRosterSource(_ => s.Roster with { Hubs = ["somebody-else"] });
        var reconciler = new HubReconciler(
            source, s.Settings, s.HubConfPath, new SignalReloader(s.Bin, () => s.Hub.Pid),
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail }, new SysLeafKicker(s.System), new MonitorConfigLoadTime(s.Settings.Monitor!), new NatsConfigChecker(s.Bin));
        await Assert.ThrowsAsync<RosterIncompleteException>(() => reconciler.ReconcileAsync());
        Assert.Equal(before, await File.ReadAllTextAsync(s.HubConfPath));
    }

    [Fact]
    public async Task ANodeReusingAHubKeyIsLeftOutAndARefusedConfigIsNeverApplied()
    {
        await using var f = await ApiFixture.StartAsync();
        var s = f.Scope;
        var reuse = false;
        var source = new Service.DelegateRosterSource(_ => !reuse ? s.Roster : s.Roster with
        {
            Nodes = s.Roster.Nodes.Select(n => n.Id == "node-n" ? n with { NKey = s.ServiceKey.Public } : n).ToList(),
        });
        var checker = new SwitchChecker(new NatsConfigChecker(s.Bin));
        var reconciler = new HubReconciler(
            source, s.Settings, s.HubConfPath, new SignalReloader(s.Bin, () => s.Hub.Pid),
            new Dictionary<string, MailStore> { [LoopbackScope.Scope] = s.Mail }, new SysLeafKicker(s.System),
            new MonitorConfigLoadTime(s.Settings.Monitor!), checker);
        await reconciler.ReconcileAsync();

        reuse = true;
        var r = await reconciler.ReconcileAsync();
        Assert.Contains(r.Problems, p => p.Contains("node node-n left out", StringComparison.Ordinal));

        reuse = false;
        checker.Refuse = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => reconciler.ReconcileAsync());
        checker.Refuse = false;
        Assert.True((await reconciler.ReconcileAsync()).ConfigChanged, "a refused config must not count as applied");
    }

    private static StoredRosterSource Source(ApiFixture f) =>
        new(new Dictionary<string, (RosterStore, IRecordVerifier)> { [LoopbackScope.Scope] = (f.Roster, f.Verifier) });

    private static HubReconciler Make(ApiFixture f, IServerReloader reloader) => new(
        Source(f),
        f.Scope.Settings,
        f.Scope.HubConfPath,
        reloader,
        new Dictionary<string, MailStore> { [LoopbackScope.Scope] = f.Scope.Mail },
        new SysLeafKicker(f.Scope.System), new MonitorConfigLoadTime(f.Scope.Settings.Monitor!), new NatsConfigChecker(f.Scope.Bin));

    private static async Task<ulong> CountAsync(LoopbackScope s, string mailbox)
    {
        var info = await new NatsJSContext(s.Service).GetStreamAsync(
            MailNames.Stream,
            new NATS.Client.JetStream.Models.StreamInfoRequest { SubjectsFilter = MailNames.MailboxSubject(LoopbackScope.Scope, mailbox) });
        return info.Info.State.Subjects?.Values.Aggregate(0UL, (a, b) => a + (ulong)b) ?? 0;
    }

    private sealed class FlakyKicker(ILeafKicker inner) : ILeafKicker
    {
        public bool FailNext { get; set; }

        public Task<int> KickScopeLeafsAsync(string scope, CancellationToken ct = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("kick failed");
            }

            return inner.KickScopeLeafsAsync(scope, ct);
        }
    }

    private sealed class SwitchChecker(IConfigChecker inner) : IConfigChecker
    {
        public bool Refuse { get; set; }

        public Task CheckAsync(string path, CancellationToken ct = default) =>
            Refuse ? throw new InvalidDataException("refused") : inner.CheckAsync(path, ct);
    }

    private sealed class NoKicker : ILeafKicker
    {
        public Task<int> KickScopeLeafsAsync(string scope, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FlakyReloader(IServerReloader inner) : IServerReloader
    {
        public bool FailNext { get; set; }

        public Task ReloadAsync(CancellationToken ct = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("signal failed");
            }

            return inner.ReloadAsync(ct);
        }
    }
}
