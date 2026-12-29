using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Tests.Node;

/// <summary>
/// Fail-back on fakes (contracts 3.1): the full config is written and reloaded first; an attempt is one reload that
/// flips the spelling of the full ordered list; failed attempts back off exponentially; hub changes are reported.
/// </summary>
public sealed class FailBackMonitorTests : IDisposable
{
    private const string H1 = "nats-leaf://127.0.0.1:7422";
    private const string H2 = "nats-leaf://127.0.0.1:7423";
    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-agent-test-").FullName;
    private readonly FakeTimeProvider clock = new();
    private readonly FakeLeafs leafs = new();
    private readonly FakeProbe probe = new();
    private readonly FakeReloader reloader;
    private readonly List<string> changed = [];
    private readonly List<string> warnings = [];
    private readonly List<string> back = [];
    private readonly NodeConfigFile config;
    private readonly FailBackMonitor monitor;

    public FailBackMonitorTests()
    {
        var settings = TestNodeSettings.Create(dir, "127.0.0.1:4222", "127.0.0.1:8222", [TestNodeSettings.Scope("scope-a", H1, H2)]);
        config = new NodeConfigFile(Path.Combine(dir, "node.conf"), settings);
        reloader = new FakeReloader(() => File.ReadAllText(config.Path), leafs);
        monitor = new FailBackMonitor(config, leafs, probe, reloader, clock, changed.Add, new FailBackOptions { PollEvery = TimeSpan.Zero, AttemptPolls = 3 }, warnings.Add, back.Add);
    }

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public async Task TheFirstCheck_WritesAndReloadsTheFullConfig()
    {
        leafs.OnPort(7422);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Single(reloader.Configs);
        Assert.Contains("urls: [\"" + H1 + "\", \"" + H2 + "\"], account: \"scope-a\", no_randomize: true", reloader.Configs[0]);
        await CheckForAsync(TimeSpan.FromMinutes(1));
        Assert.Single(reloader.Configs);
    }

    [Fact]
    public async Task AFailedStartReload_IsRetriedBeforeAnythingElse()
    {
        leafs.OnPort(7423);
        reloader.FailNext = 2;
        await monitor.CheckAsync(CancellationToken.None);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Empty(reloader.Configs);
        Assert.Equal(-1, monitor.ConnectedHub("scope-a"));
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Single(reloader.Configs);
        Assert.Equal(1, monitor.ConnectedHub("scope-a"));
    }

    [Fact]
    public async Task OffThePreferredHub_WaitsTheSettleTimeAndForTheProbe()
    {
        leafs.OnPort(7423);
        await CheckForAsync(TimeSpan.FromSeconds(9));
        Assert.Single(reloader.Configs);

        probe.Up = false;
        await CheckForAsync(TimeSpan.FromSeconds(30));
        Assert.Single(reloader.Configs);
        Assert.True(probe.Calls > 0);
    }

    [Fact]
    public async Task AnAttempt_IsOneReloadOfTheFullListInItsOtherSpelling()
    {
        leafs.OnPort(7423);
        leafs.OnFlipMoveTo = 7422;
        await CheckForAsync(TimeSpan.FromSeconds(12));

        Assert.Equal(2, reloader.Configs.Count);
        Assert.Contains("urls: [\"" + H1 + "/\", \"" + H2 + "/\"], account: \"scope-a\", no_randomize: true", reloader.Configs[1]);
        Assert.Equal((1, 1), monitor.Totals);
        Assert.True(config.IsAlternate("scope-a"));
        await CheckForAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(2, reloader.Configs.Count);
        Assert.Equal(0, monitor.ConnectedHub("scope-a"));
    }

    [Fact]
    public async Task FailedAttempts_BackOffExponentially()
    {
        leafs.OnPort(7423);
        var attempts = new List<double>();
        for (var t = 0; t < 200; t += 2)
        {
            var before = monitor.Totals.Attempts;
            await monitor.CheckAsync(CancellationToken.None);
            if (monitor.Totals.Attempts > before)
            {
                attempts.Add(t);
            }

            clock.Advance(TimeSpan.FromSeconds(2));
        }

        var gaps = attempts.Zip(attempts.Skip(1), (a, b) => b - a).ToList();
        Assert.True(gaps.Count >= 3, string.Join(",", gaps));
        Assert.True(gaps[1] > gaps[0] && gaps[2] > gaps[1], string.Join(",", gaps));
        Assert.Equal(0, monitor.Totals.Succeeded);
    }

    [Fact]
    public async Task AnAttemptThatThrows_CountsAsFailedAndCoolsDown()
    {
        leafs.OnPort(7423);
        leafs.ThrowAfterFlip = true;
        await CheckForAsync(TimeSpan.FromSeconds(12));
        Assert.Equal((1, 0), monitor.Totals);

        // The attempt came at 10 s; after one failure the next may come 20 s later, at 30 s, not before.
        await CheckForAsync(TimeSpan.FromSeconds(14));
        Assert.Equal(1, monitor.Totals.Attempts);
        await CheckForAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, monitor.Totals.Attempts);
    }

    // A preferred hub that takes the leaf and drops it soon after must not reset the backoff.
    [Fact]
    public async Task ASuccessCountsOnlyAfterTheLeafStayed()
    {
        leafs.OnPort(7423);
        leafs.OnFlipMoveTo = 7422;
        await CheckForAsync(TimeSpan.FromSeconds(12));
        Assert.Equal((1, 1), monitor.Totals);

        leafs.OnPort(7423);
        await CheckForAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, monitor.Totals.Attempts);
        await CheckForAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(2, monitor.Totals.Attempts);
    }

    [Fact]
    public async Task ALeafOnNoHubUrl_IsWarnedOnce()
    {
        leafs.OnPort(9999);
        await CheckForAsync(TimeSpan.FromSeconds(6));
        Assert.Single(warnings);
        Assert.Contains("matches none of its hub URLs", warnings[0], StringComparison.Ordinal);
        Assert.Equal(1, monitor.UnmatchedLeafs);
        leafs.OnPort(7422);
        await monitor.CheckAsync(CancellationToken.None);
        leafs.OnPort(9999);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public async Task HubChanges_AreReportedIncludingTheFirstAndAFlapOnTheSameHubIsALinkBack()
    {
        leafs.OnPort(7422);
        await monitor.CheckAsync(CancellationToken.None);
        leafs.None();
        await monitor.CheckAsync(CancellationToken.None);
        leafs.OnPort(7422);
        await monitor.CheckAsync(CancellationToken.None);
        leafs.OnPort(7423);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(["scope-a", "scope-a"], changed);
        Assert.Equal(["scope-a"], back);
    }

    // A flapping leaf clears the publish backoff at most once per LinkBackEvery (30 s), not on every flap; the flaps
    // inside the window count once, when it is over.
    [Fact]
    public async Task AFlappingLeaf_IsALinkBackAtMostOncePer30Seconds()
    {
        leafs.OnPort(7422);
        await monitor.CheckAsync(CancellationToken.None);
        for (var flap = 0; flap < 10; flap++)
        {
            leafs.None();
            await monitor.CheckAsync(CancellationToken.None);
            leafs.OnPort(7422);
            await monitor.CheckAsync(CancellationToken.None);
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.Single(back);
        clock.Advance(TimeSpan.FromSeconds(10));
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, back.Count);
        clock.Advance(TimeSpan.FromMinutes(2));
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, back.Count);
    }

    // A leaf that dropped and redialed inside one poll gap never shows as down; its connection id is new.
    [Fact]
    public async Task ARedialInsideOnePollGap_IsALinkBackByItsConnectionId()
    {
        leafs.OnPort(7422, id: 5);
        await monitor.CheckAsync(CancellationToken.None);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Empty(back);
        leafs.OnPort(7422, id: 6);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(["scope-a"], back);
        Assert.Equal(["scope-a"], changed);
    }

    [Fact]
    public async Task TheSameConnectionIdOfARestartedNodeServer_IsALinkBack()
    {
        leafs.OnPort(7422, id: 5, serverId: "s1");
        await monitor.CheckAsync(CancellationToken.None);
        leafs.OnPort(7422, id: 5, serverId: "s2");
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(["scope-a"], back);
        Assert.Single(changed);
    }

    [Fact]
    public async Task ARedialInsideTheLinkBackWindow_IsReportedAtItsEnd()
    {
        leafs.OnPort(7422, id: 5);
        await monitor.CheckAsync(CancellationToken.None);
        leafs.OnPort(7422, id: 6);
        await monitor.CheckAsync(CancellationToken.None);
        leafs.OnPort(7422, id: 7);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Single(back);
        clock.Advance(TimeSpan.FromSeconds(31));
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, back.Count);
    }

    [Fact]
    public async Task AnotherConfigFile_ReadsTheSpellingOnDisk()
    {
        leafs.OnPort(7423);
        leafs.OnFlipMoveTo = 7422;
        await CheckForAsync(TimeSpan.FromSeconds(12));
        Assert.True(config.IsAlternate("scope-a"));

        var again = new NodeConfigFile(config.Path, config.Settings);
        again.LoadSpellings();
        Assert.True(again.IsAlternate("scope-a"));
    }

    private async Task CheckForAsync(TimeSpan span)
    {
        for (var t = TimeSpan.Zero; t <= span; t += TimeSpan.FromSeconds(2))
        {
            await monitor.CheckAsync(CancellationToken.None);
            clock.Advance(TimeSpan.FromSeconds(2));
        }
    }

    private sealed class FakeLeafs : ILeafStatus
    {
        private List<LeafLink> links = [];
        private bool flipped;

        public int? OnFlipMoveTo { get; set; }

        public bool ThrowAfterFlip { get; set; }

        public void OnPort(int port, ulong id = 0, string serverId = "s1") => links = [new LeafLink("scope-a", "127.0.0.1", port, "h", id, serverId)];

        public void None() => links = [];

        public void Reloaded(string configText)
        {
            flipped = configText.Contains(H1 + "/", StringComparison.Ordinal);
            if (OnFlipMoveTo is { } port && flipped)
            {
                OnPort(port);
            }
        }

        public Task<IReadOnlyList<LeafLink>> GetAsync(CancellationToken ct)
        {
            if (ThrowAfterFlip && flipped)
            {
                ThrowAfterFlip = false;
                throw new InvalidOperationException("monitor broke");
            }

            return Task.FromResult<IReadOnlyList<LeafLink>>(links);
        }
    }

    private sealed class FakeProbe : IHubProbe
    {
        public bool Up { get; set; } = true;

        public int Calls { get; private set; }

        public Task<bool> ReachableAsync(string url, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Up && url == H1);
        }
    }

    private sealed class FakeReloader(Func<string> read, FakeLeafs leafs) : IServerReloader
    {
        public List<string> Configs { get; } = [];

        public int FailNext { get; set; }

        public Task ReloadAsync(CancellationToken ct)
        {
            Assert.False(ct.CanBeCanceled);
            if (FailNext > 0)
            {
                FailNext--;
                throw new IOException("reload failed");
            }

            var text = read();
            Configs.Add(text);
            leafs.Reloaded(text);
            return Task.CompletedTask;
        }
    }
}
