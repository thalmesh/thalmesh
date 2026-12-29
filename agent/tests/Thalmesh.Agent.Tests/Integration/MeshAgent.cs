using NATS.Client.Core;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Tests.Fakes;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>A running agent on a node of a <see cref="RenderedMesh"/>, wired like the executable, with plain crypto.</summary>
internal sealed record MeshAgent(AgentRuntime Runtime, FailBackMonitor Monitor)
{
    private const string Scope = "scope-a";

    /// <summary>Starts the agent of node; it runs until ct. replay false leaves the monitor's reports unanswered.</summary>
    public static async Task<MeshAgent> StartAsync(RenderedMesh mesh, string node, IReadOnlyList<string> hubs, CancellationToken ct, bool replay = true)
    {
        var n = mesh.Nodes[node];
        var roster = new FakeRoster(Scope, node);
        foreach (var (name, other) in mesh.Nodes)
        {
            roster.With(name, other.Mailbox);
        }

        roster.Hubs = [.. hubs];
        var crypto = new PlainCrypto(node);
        crypto.OwnKeys.Add(Convert.ToHexStringLower(FakeRoster.KeyIdOf(Scope, node)));
        var connections = new AgentConnections(
            await mesh.ConnectAsync(node, n.Keys.AgentState),
            await mesh.ConnectAsync(node, n.Keys.Agent),
            new Dictionary<string, INatsConnection> { [Scope] = await mesh.ConnectAsync(node, n.Keys.Scope, "_INBOX_" + n.Mailbox) });
        var runtime = await AgentRuntime.CreateAsync(connections, roster, crypto, TimeProvider.System, new AgentRuntimeOptions { Scopes = [Scope], PassEvery = TimeSpan.FromMilliseconds(200) }, new StderrAgentLog(), ct);
        var monitor = new FailBackMonitor(
            n.Config,
            new MonitorLeafStatus(new HttpClient(), n.Config.Settings.Monitor),
            new TcpHubProbe(TimeSpan.FromSeconds(1)),
            new SignalReloader(n.Config.Settings.PidFile),
            TimeProvider.System,
            replay ? runtime.OnHubChanged : _ => { },
            new FailBackOptions { CheckEvery = TimeSpan.FromMilliseconds(300) },
            linkBack: replay ? runtime.OnLinkBack : null);
        runtime.Attach(monitor);
        _ = Task.Run(() => runtime.RunAsync(ct), ct);
        return new MeshAgent(runtime, monitor);
    }
}
