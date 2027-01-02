using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Nats.Node;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Send;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// The node agent wired on NATS: its buckets on the node server's AGENT account, the local bridge and LOCAL_IN on
/// LOCAL, the outbox pass, the mailbox puller and the receiver tick, each kept alive by the supervisor. It only ever
/// connects to its own node server: as the agent in AGENT and in LOCAL, and once per scope account (contracts 2.1,
/// 3.1). Step 3's roster and seal/open come in as interfaces. Replays after the leaf moves to another hub are
/// triggered by the fail-back monitor (<see cref="OutboxSender.Reconnected"/>), not by these local connections.
/// </summary>
public sealed class AgentRuntime
{
    private readonly AgentRuntimeOptions options;
    private readonly LoopSupervisor supervisor;
    private readonly DeliveryEventPublisher events;
    private readonly LocalBridge bridge;
    private readonly MailboxPuller puller;
    private readonly WakeWatch wake;
    private Proto.AgentStatus status = new();
    private FailBackMonitor? failBack;
    private readonly List<(string Name, TimeSpan? Every, Func<CancellationToken, Task> Body)> extraLoops = [];
    private readonly List<LocalHandler> localHandlers = [];
    private bool running;
    private readonly IRosters rosters;

    private AgentRuntime(INatsConnection local, IReadOnlyDictionary<string, INatsConnection> scopes, IRosters rosters, IEnvelopeCrypto crypto, TimeProvider clock, AgentRuntimeOptions options, NodeStorage storage, IAgentLog log)
    {
        this.options = options;
        this.rosters = rosters;
        supervisor = new LoopSupervisor(log, clock);
        events = new DeliveryEventPublisher(local);
        var jsByScope = scopes.ToDictionary(s => s.Key, s => (INatsJSContext)new NatsJSContext(s.Value));
        var publisher = new JetStreamPublisher(scope => jsByScope.GetValueOrDefault(scope), options.PublishTimeout);
        var idempotency = new IdempotencyStore(storage.OutboxIdem);
        Outbox = new OutboxSender(new OutboxStore(storage.Outbox), publisher, clock, null, events, idempotency);
        var factory = new EnvelopeFactory(rosters, crypto, new SendCounter(storage.OutboxSeq), clock);
        Send = new SendService(factory, Outbox, idempotency);
        Receiver = new MailReceiver(
            rosters,
            crypto,
            new InboxStore(storage.Inbox),
            new LaneStore(storage.Lanes),
            new LocalInDelivery(new NatsJSContext(local)),
            new AckBatcher(factory, publisher, clock),
            Outbox,
            clock)
        {
            TracksLink = true,
        };
        bridge = new LocalBridge(local, Send, Outbox, rosters, () => status, supervisor, log);
        puller = new MailboxPuller(rosters, options.Scopes, scope => scopes[scope], Receiver, options.HubDomain, log);
        wake = new WakeWatch(clock, () => Outbox.Resumed());
    }

    /// <summary>The sending half.</summary>
    public OutboxSender Outbox { get; }

    /// <summary>The local send service.</summary>
    public SendService Send { get; }

    /// <summary>The receiving half.</summary>
    public MailReceiver Receiver { get; }

    /// <summary>The local bridge (for its refusal count).</summary>
    public LocalBridge Bridge => bridge;

    /// <summary>Failed mailbox pulls so far, per scope.</summary>
    public IReadOnlyDictionary<string, long> PullFailures => puller.Failures;

    /// <summary>Loop failures so far, per loop.</summary>
    public IReadOnlyDictionary<string, int> LoopFailures => supervisor.Failures;

    /// <summary>
    /// Opens the node's buckets (on the AGENT connection) and LOCAL_IN (on the LOCAL connection) and builds the agent.
    /// </summary>
    public static async Task<AgentRuntime> CreateAsync(AgentConnections connections, IRosters rosters, IEnvelopeCrypto crypto, TimeProvider clock, AgentRuntimeOptions options, IAgentLog log, CancellationToken ct = default)
    {
        var storage = await NodeStorage.OpenAsync(new NatsJSContext(connections.Agent), new NatsJSContext(connections.Local), ct);
        return new AgentRuntime(connections.Local, connections.Scopes, rosters, crypto, clock, options, storage, log);
    }

    /// <summary>
    /// Adds the leaf monitor with fail-back: it runs with the other loops, every change of the hub a scope's leaf is
    /// on replays the outbox (the new hub may never have stored its entries), and it fills the status's leaf fields.
    /// Create it with <see cref="OnHubChanged"/> and <see cref="OnLinkBack"/> as its callbacks.
    /// </summary>
    public void Attach(FailBackMonitor monitor)
    {
        if (running)
        {
            throw new InvalidOperationException("attach the leaf monitor before RunAsync");
        }

        failBack = monitor;
    }

    /// <summary>
    /// Adds a loop that runs under the supervisor with the others: every interval when one is given, else as a
    /// long-running body that is restarted when it ends. Add loops before RunAsync.
    /// </summary>
    public void AddLoop(string name, TimeSpan? every, Func<CancellationToken, Task> body)
    {
        if (running)
        {
            throw new InvalidOperationException("add loops before RunAsync");
        }

        extraLoops.Add((name, every, body));
    }

    /// <summary>Adds a local request handler to the bridge (served with the others); add handlers before RunAsync.</summary>
    public void AddLocalHandler(LocalHandler handler)
    {
        if (running)
        {
            throw new InvalidOperationException("add handlers before RunAsync");
        }

        localHandlers.Add(handler);
    }

    /// <summary>The callback for the fail-back monitor: the scope's leaf moved to another hub.</summary>
    public void OnHubChanged(string scope) => Outbox.Reconnected(scope);

    /// <summary>The callback for the fail-back monitor: the scope's leaf is back on the hub it was on.</summary>
    public void OnLinkBack(string scope) => Outbox.Resumed(scope);

    /// <summary>Runs every loop until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        running = true;
        try
        {
            await Task.WhenAll(
                bridge.RunAsync(ct, localHandlers),
                supervisor.KeepAsync("mailbox pull", puller.RunAsync, ct),
                supervisor.KeepAsync("delivery events", events.RunAsync, ct),
                supervisor.EveryAsync("outbox pass", options.PassEvery, t => Outbox.PassAsync(t), ct),
                supervisor.EveryAsync("receiver tick", options.PassEvery, t => Receiver.TickAsync(t), ct),
                supervisor.EveryAsync("status", options.PassEvery, async t => status = await BuildStatusAsync(t), ct),
                supervisor.KeepAsync("wake watch", wake.RunAsync, ct),
                failBack is null ? Task.CompletedTask : supervisor.KeepAsync("fail-back", failBack.RunAsync, ct),
                Task.WhenAll(extraLoops.Select(l => l.Every is { } every ? supervisor.EveryAsync(l.Name, every, l.Body, ct) : supervisor.KeepAsync(l.Name, l.Body, ct))));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // stopping
        }
    }

    private async Task<Proto.AgentStatus> BuildStatusAsync(CancellationToken ct)
    {
        var outbox = await Outbox.StatusAsync(ct);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = new Proto.AgentStatus { AtUnixMs = now };
        foreach (var scope in options.Scopes)
        {
            var depth = outbox.Scopes.GetValueOrDefault(scope);
            var hub = failBack?.ConnectedHub(scope) ?? -1;
            var hubs = rosters.For(scope)?.Hubs ?? [];
            result.Scopes.Add(new Proto.ScopeStatus
            {
                Scope = scope,
                LeafUp = hub >= 0,
                ConnectedHub = hub >= 0 && hub < hubs.Count ? hubs[hub] : string.Empty,
                OutboxDepth = (uint)(depth?.Pending ?? 0),
                OldestPendingMs = depth is null ? 0 : now - depth.OldestEnqueuedAtMs,
                OutboxRetrying = (uint)(depth?.Retrying ?? 0),
                PullFailures = (ulong)puller.Failures.GetValueOrDefault(scope),
            });
        }

        return result;
    }
}
