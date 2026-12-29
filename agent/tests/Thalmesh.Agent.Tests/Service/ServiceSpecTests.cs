using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

public sealed class ServiceSpecTests
{
    [Theory]
    [InlineData("/usr/local/share/dotnet/dotnet")]
    [InlineData(null)]
    public void Create_RefusesAFrameworkDependentRun(string? executable)
    {
        Assert.Throws<ServiceException>(() => ServiceSpec.Create(executable, "agent.json", "/state", "/bin/nats-server", "/state/server/server.conf"));
    }

    [Fact]
    public void Create_MakesTheConfigPathAbsolute()
    {
        var spec = ServiceSpec.Create("/opt/thalmesh-agent", "agent.json", "/state", "/bin/nats-server", "/state/server/server.conf");

        Assert.Equal(Path.GetFullPath("agent.json"), spec.ConfigFile);
    }

    [Theory]
    [InlineData("bin/nats-server")]
    [InlineData("/bin/nats\nserver")]
    public void Create_RefusesANatsServerPathThatCannotBeWritten(string natsServer)
    {
        Assert.Throws<ServiceException>(() => ServiceSpec.Create("/opt/thalmesh-agent", "/agent.json", "/state", natsServer, "/state/server/server.conf"));
    }
}
