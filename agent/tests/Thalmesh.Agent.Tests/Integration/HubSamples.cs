using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>Samples a scope's connected hub every 50 ms, so a test can see a drop that a slower check would miss.</summary>
internal sealed class HubSamples(FailBackMonitor monitor, string scope)
{
    private readonly List<int> samples = [];

    public int Count
    {
        get
        {
            lock (samples)
            {
                return samples.Count;
            }
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            lock (samples)
            {
                samples.Add(monitor.ConnectedHub(scope));
            }

            try
            {
                await Task.Delay(50, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public List<int> From(int index)
    {
        lock (samples)
        {
            return [.. samples.Skip(index)];
        }
    }
}
