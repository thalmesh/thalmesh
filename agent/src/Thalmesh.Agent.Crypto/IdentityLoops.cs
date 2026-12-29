using NATS.Client.Core;
using Thalmesh.Agent.Nats;
using Thalmesh.Identity.Epoch;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// Adds a scope's identity loops to the agent: the roster watch and a full refresh every five minutes (contracts
/// 1.5, 3.3), and the epoch rotation (contracts 1.3): at start and then every hour it rotates when the newest key is
/// a day old, publishes the newest key's record to the hub, marks older keys superseded and deletes those past 8 days.
/// </summary>
public static class IdentityLoops
{
    /// <summary>Wires the loops of one scope; call before RunAsync.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static RosterSync Attach(AgentRuntime runtime, string scope, string node, INatsConnection scopeConnection, RosterCopy copy, IdentityRosters rosters, ScopeKeys keys, TimeProvider clock)
    {
        var hub = new HubRosterClient(scopeConnection, scope, TimeSpan.FromSeconds(3));
        var sync = new RosterSync(scope, hub, copy, rosters, new OutboxRosterEvents(runtime.Outbox));
        runtime.AddLoop("roster watch " + scope, null, sync.WatchAsync);
        runtime.AddLoop("roster refresh " + scope, sync.RefreshEvery, sync.RefreshAsync);
        var publisher = new HubEpochPublisher(scope, hub, copy, TimeSpan.FromSeconds(5), sync.ReloadAsync);
        runtime.AddLoop("epoch rotation " + scope, TimeSpan.FromHours(1), ct => Task.Run(
            () => EpochRotation.Rotate(keys.EpochKeys, keys.Signer, scope, node, publisher, clock.GetUtcNow().ToUnixTimeMilliseconds(), EpochRotation.NodeInterval),
            ct));
        return sync;
    }
}
