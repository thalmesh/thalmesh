using System.Net.Security;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Records;

namespace Thalmesh.Hub.Service;

/// <summary>
/// Builds the hub-to-hub parts of each scope that has a peer seed and a peer CA: the roster copy from the other hubs,
/// the shared leases of all other roles, and, when the local agent is configured, the hub-role lease loop.
/// </summary>
internal static class PeerWiring
{
    public static (List<Func<CancellationToken, Task>> Runners, List<IAsyncDisposable> Owned) Create(
        ServiceOptions o, HubSettings settings, IReadOnlyList<HubScope> scopes, Action<string> log)
    {
        var runners = new List<Func<CancellationToken, Task>>();
        var owned = new List<IAsyncDisposable>();
        var local = o.LocalAgent is null ? null : LocalAgent(o.LocalAgent, log);
        if (local is null)
        {
            log("hub-role lease loop off: no local_agent configured");
        }
        else
        {
            owned.Add(local);
        }

        foreach (var s in scopes)
        {
            var opts = o.Scopes.Single(x => x.Scope == s.Scope);
            if (Links(s, opts, settings.Scopes.Single(x => x.Scope == s.Scope).Node, log) is not { } links)
            {
                continue;
            }

            owned.Add(links);
            var scopeLog = (string m) => log($"{s.Scope}: {m}");
            var copier = new RosterCopier(s.Scope, links, s.Roster, s.Service, TimeProvider.System, scopeLog);
            runners.Add(copier.RunAsync);
            var roster = s.Roster;
            s.Api.Share = new RoleLeaseShare(s.Scope, links, () => roster.Published, h => copier.CaughtUpWith([h]), s.Api.MergeLeaseAsync, TimeProvider.System, scopeLog);
            runners.Add(s.Api.Share.RunAsync);
            if (local is not null)
            {
                runners.Add(Loop(s, links, local, CaughtUpGate(copier), scopeLog).RunAsync);
            }
        }

        return (runners, owned);
    }

    /// <summary>
    /// The lease loop's caught-up check: every hub that answered this look (a holder that answers is one of them) has
    /// been read in full since it was last unreachable. A dead or revoked holder does not answer and is no target, so
    /// it never blocks the takeover of its stale or void lease.
    /// </summary>
    internal static Func<PeerLeaseSnapshot, bool> CaughtUpGate(RosterCopier copier) => snap => copier.CaughtUpWith(snap.Reachable);

    private static NatsConnection LocalAgent(LocalAgentOptions a, Action<string> log) => LastingConnection.Create(NatsOpts.Default with
    {
        Url = a.Url,
        Name = "thalmesh-hub lease signer",
        AuthOpts = SeedFile.Read(a.SeedFile),
        InboxPrefix = LocalAgentLeaseSigner.InboxPrefix,
    }, "local agent", log);

    private static PeerLinks? Links(HubScope s, ServiceScope opts, string node, Action<string> log)
    {
        if (opts.PeerSeedFile is null)
        {
            log($"{s.Scope}: hub-to-hub copy and lease loop off: no peer_seed_file configured; role leases are not shared with other hubs");
            return null;
        }

        if (opts.PeerCaFile is null)
        {
            // Never the OS trust store: against the scope's private CA every peer would look unreachable and
            // each hub would take the role after the takeover period.
            log($"{s.Scope}: hub-to-hub copy and lease loop refused to start: peer_seed_file is set but peer_ca_file is not; role leases are not shared with other hubs");
            return null;
        }

        RemoteCertificateValidationCallback validate = new PinnedCa(opts.PeerCaFile).Validate;
        var roster = s.Roster;
        return new PeerLinks(
            node,
            s.Service,
            () => StoredRosterSource.ToSnapshot(s.Scope, roster.Published),
            SeedFile.Read(opts.PeerSeedFile),
            validate,
            m => log($"{s.Scope}: {m}"));
    }

    private static HubLeaseLoop Loop(HubScope s, PeerLinks links, INatsConnection local, Func<PeerLeaseSnapshot, bool> caughtUp, Action<string> log)
    {
        var roster = s.Roster;
        var node = links.Self;
        var peers = new WssPeerLeases(s.Scope, links, () => roster.Published, s.Verifier, log);
        var signer = new LocalAgentLeaseSigner(
            local,
            s.Scope,
            node,
            () => roster.Published.ValidNode(node)?.IdentityPublicKey.ToByteArray(),
            s.Verifier,
            TimeProvider.System);
        var decider = new HubLeaseDecider(node, TimeProvider.System, LeaseStore.Takeover);
        return new HubLeaseLoop(decider, peers, signer, () => HubOrder(roster.Published), caughtUp, log);
    }

    // The scope's hubs that are valid nodes allowed the hub role, in ScopeRecord order: the LEASE store's own rule.
    private static List<string> HubOrder(RosterState state) =>
        state.Scope?.Hubs.Where(h => state.ValidNode(h)?.RolesAllowed.Contains(HubLeaseLoop.Role) == true).ToList() ?? [];
}
