using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class NatsServerPathTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-service-test-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void NextToTheAgent_ComesBeforePath()
    {
        var agent = Executable("opt bin", "thalmesh-agent");
        var beside = Executable("opt bin", "nats-server");
        var onPath = Executable("path", "nats-server");

        Assert.Equal(beside, NatsServerPath.Find(agent, Path.GetDirectoryName(onPath)));
    }

    [Fact]
    public void OnPath_TheFirstExecutableOneWins_AndALinkIsKept()
    {
        var agent = Executable("opt", "thalmesh-agent");
        var notExecutable = Path.Combine(dir, "a", "nats-server");
        Directory.CreateDirectory(Path.GetDirectoryName(notExecutable)!);
        File.WriteAllText(notExecutable, "x");
        var target = Executable("Cellar/nats-server/2.15.4/bin", "nats-server");
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        var link = Path.Combine(dir, "bin", "nats-server");
        File.CreateSymbolicLink(link, target);

        Assert.Equal(link, NatsServerPath.Find(agent, "relative:" + Path.Combine(dir, "a") + ":" + Path.Combine(dir, "bin")));
    }

    [Fact]
    public void NoneFound_SaysWhereItLooked()
    {
        var agent = Executable("opt", "thalmesh-agent");

        var error = Assert.Throws<ServiceException>(() => NatsServerPath.Find(agent, Path.Combine(dir, "empty")));

        Assert.Contains("nor on PATH", error.Message);
    }

    private string Executable(string folder, string name)
    {
        var path = Path.Combine(dir, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
