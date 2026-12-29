using System.Xml;
using System.Xml.Linq;
using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LaunchAgentPlistTests : IDisposable
{
    private static readonly ServiceSpec Spec = new("/opt/a & b/thalmesh-agent", "/cfg/<x>/agent.json", "/state", "/opt/a & b/nats-server", "/state/server/server.conf");

    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-service-test-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void Render_HoldsTheJobDefinition_AndKeepsSpecialCharacters()
    {
        var keys = Keys(LaunchAgentPlist.Render(LaunchdJob.Agent(Spec)));

        Assert.Equal("com.thalmesh.agent", keys["Label"].Value);
        Assert.Equal([Spec.Executable, "run", Spec.ConfigFile], keys["ProgramArguments"].Elements().Select(e => e.Value));
        Assert.Equal("true", keys["RunAtLoad"].Name.LocalName);
        Assert.Equal("true", keys["KeepAlive"].Name.LocalName);
        Assert.Equal("10", keys["ThrottleInterval"].Value);
        Assert.Equal("63", keys["Umask"].Value);
        Assert.Equal("/state/logs/agent.out.log", keys["StandardOutPath"].Value);
        Assert.Equal("/state/logs/agent.err.log", keys["StandardErrorPath"].Value);
    }

    [Fact]
    public void Render_TheServerJob_RunsNatsServerOnTheRenderedConfig()
    {
        var keys = Keys(LaunchAgentPlist.Render(LaunchdJob.Server(Spec)));

        Assert.Equal("com.thalmesh.nats-server", keys["Label"].Value);
        Assert.Equal([Spec.NatsServer, "-c", "/state/server/server.conf"], keys["ProgramArguments"].Elements().Select(e => e.Value));
        Assert.Equal("true", keys["KeepAlive"].Name.LocalName);
        Assert.Equal("/state/logs/nats-server.err.log", keys["StandardErrorPath"].Value);
    }

    [Fact]
    public void Render_RefusesAControlCharacterInAnArgument()
    {
        Assert.Throws<ServiceException>(() => LaunchAgentPlist.Render(LaunchdJob.Agent(Spec) with { Arguments = ["/a", "b\u0007"] }));
    }

    [Theory]
    [InlineData("/a\nb")]
    [InlineData("/a\u0001b")]
    [InlineData("relative/path")]
    public void Check_RefusesAPathThatCannotBeWritten(string path)
    {
        Assert.Throws<ServiceException>(() => (Spec with { ConfigFile = path }).Check());
    }

    [Fact]
    public async Task Render_PassesPlutil()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        var file = Path.Combine(dir, "job.plist");
        await File.WriteAllTextAsync(file, LaunchAgentPlist.Render(LaunchdJob.Agent(Spec)));
        await File.WriteAllTextAsync(Path.Combine(dir, "server.plist"), LaunchAgentPlist.Render(LaunchdJob.Server(Spec)));

        var result = await new ProcessRunner().RunAsync("/usr/bin/plutil", ["-lint", file, Path.Combine(dir, "server.plist")], CancellationToken.None);

        Assert.True(result.ExitCode == 0, result.Message);
    }

    private static Dictionary<string, XElement> Keys(string plist)
    {
        using var reader = XmlReader.Create(new StringReader(plist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        var items = XDocument.Load(reader).Root!.Element("dict")!.Elements().ToList();
        return items.Chunk(2).ToDictionary(pair => pair[0].Value, pair => pair[1]);
    }
}
