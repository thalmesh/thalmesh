using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

public sealed class ServiceCommandTests
{
    private readonly FakeServiceManager manager = new();
    private readonly StringWriter output = new();
    private readonly StringWriter error = new();

    [Theory]
    [InlineData("")]
    [InlineData("install")]
    [InlineData("install a b")]
    [InlineData("uninstall now")]
    [InlineData("run agent.json")]
    [InlineData("restart")]
    public async Task AnythingElse_IsAUsageError(string line)
    {
        var code = await RunAsync(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(64, code);
        Assert.Contains("usage:", error.ToString());
        Assert.Empty(manager.Calls);
    }

    [Fact]
    public async Task InstallAndUninstall_AskTheManager()
    {
        Assert.Equal(0, await RunAsync("install", "agent.json"));
        Assert.Equal(0, await RunAsync("uninstall"));

        Assert.Equal(["install /abs/agent.json", "uninstall"], manager.Calls);
    }

    [Theory]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, false, 3)]
    [InlineData(true, false, true, 3)]
    [InlineData(false, false, true, 3)]
    public async Task Status_ReportsBoth_AndExitsZeroOnlyWhenBothAreInstalledAndRunning(bool installed, bool agentRuns, bool serverRuns, int expected)
    {
        manager.Statuses =
        [
            new ServiceStatus("agent", installed, agentRuns, agentRuns ? 9 : null, "detail"),
            new ServiceStatus("nats-server", installed, serverRuns, serverRuns ? 8 : null, "detail"),
        ];

        Assert.Equal(expected, await RunAsync("status"));
        var lines = output.ToString().Trim().Split(Environment.NewLine);
        Assert.Equal(agentRuns ? "agent: detail, pid 9" : "agent: detail", lines[0]);
        Assert.Equal(serverRuns ? "nats-server: detail, pid 8" : "nats-server: detail", lines[1]);
    }

    [Fact]
    public async Task AFailure_IsPrintedAndExitsOne()
    {
        manager.Failure = "launchd said no";

        Assert.Equal(1, await RunAsync("uninstall"));
        Assert.Contains("launchd said no", error.ToString());
    }

    [Fact]
    public async Task ABadConfig_ExitsOne()
    {
        var command = new ServiceCommand(manager, (_, _) => throw new InvalidDataException("config: bad"), output, error);

        Assert.Equal(1, await command.RunAsync(["install", "agent.json"], CancellationToken.None));
        Assert.Contains("config: bad", error.ToString());
        Assert.Empty(manager.Calls);
    }

    [Fact]
    public async Task AnUnpairedNode_IsToldToPairFirst()
    {
        var command = new ServiceCommand(manager, (_, _) => throw new ServiceException("pair this node first (thalmesh setup), then install the service"), output, error);

        Assert.Equal(1, await command.RunAsync(["install", "agent.json"], CancellationToken.None));
        Assert.Contains("pair this node first (thalmesh setup), then install the service", error.ToString());
        Assert.Empty(manager.Calls);
    }

    private Task<int> RunAsync(params string[] args)
    {
        Task<ServiceSpec> Prepare(string config, CancellationToken ct) =>
            Task.FromResult(new ServiceSpec("/x/thalmesh-agent", "/abs/" + config, "/state", "/x/nats-server", "/state/server/server.conf"));
        return new ServiceCommand(manager, Prepare, output, error).RunAsync(args, CancellationToken.None);
    }
}
