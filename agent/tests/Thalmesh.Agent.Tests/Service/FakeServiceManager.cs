using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

/// <summary>Records what the command asked for; can fail or report given statuses.</summary>
public sealed class FakeServiceManager : IServiceManager
{
    public List<string> Calls { get; } = [];

    public IReadOnlyList<ServiceStatus> Statuses { get; set; } = [new("agent", false, false, null, "not installed")];

    public string? Failure { get; set; }

    public Task InstallAsync(ServiceSpec spec, CancellationToken ct) => Record("install " + spec.ConfigFile);

    public Task UninstallAsync(CancellationToken ct) => Record("uninstall");

    public async Task<IReadOnlyList<ServiceStatus>> StatusAsync(CancellationToken ct)
    {
        await Record("status");
        return Statuses;
    }

    private Task Record(string call)
    {
        Calls.Add(call);
        return Failure is null ? Task.CompletedTask : Task.FromException(new ServiceException(Failure));
    }
}
