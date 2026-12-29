using System.Diagnostics;
using Thalmesh.Hub.Config;

namespace Thalmesh.Hub.Tests.Config;

/// <summary>
/// The rendered config of a hub of two scopes against the golden file. Set THALMESH_UPDATE_GOLDEN=1 to accept a
/// changed rendering.
/// </summary>
public sealed class RenderGoldenTests
{
    private static string Render() =>
        HubConfigRenderer.Render([TestData.Roster("scope-a"), TestData.Roster("scope-b")], TestData.Settings());

    [Fact]
    public void MatchesGolden()
    {
        var got = Render();
        var golden = TestData.File("golden/hub.conf");
        if (Environment.GetEnvironmentVariable("THALMESH_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            File.WriteAllText(golden, got);
        }

        Assert.Equal(File.ReadAllText(golden), got);
    }

    [Fact]
    public void IsStableUnderRosterOrder()
    {
        var a = TestData.Roster("scope-a");
        var shuffled = a with { Nodes = a.Nodes.Reverse().ToList() };
        var s = TestData.Settings();
        Assert.Equal(
            HubConfigRenderer.Render([a, TestData.Roster("scope-b")], s),
            HubConfigRenderer.Render([TestData.Roster("scope-b"), shuffled], s));
    }

    [Fact]
    public void NatsServerAcceptsIt()
    {
        var bin = TestData.NatsServer();
        if (bin is null)
        {
            return; // no nats-server: fetch it with scripts/fetch-tools.sh
        }

        var dir = Directory.CreateTempSubdirectory("hubconf");
        try
        {
            // nats-server -t loads the TLS files, so test without TLS but with the WebSocket on loopback.
            var s = TestData.Settings() with
            {
                Tls = null,
                LeafListen = "127.0.0.1:7422",
                WebSocket = new WebSocketSettings { Listen = "127.0.0.1:8443" },
                StoreDir = Path.Combine(dir.FullName, "js"),
            };
            var path = Path.Combine(dir.FullName, "hub.conf");
            File.WriteAllText(path, HubConfigRenderer.Render([TestData.Roster("scope-a"), TestData.Roster("scope-b")], s));
            var p = Process.Start(new ProcessStartInfo(bin!, ["-t", "-c", path]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd());
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
