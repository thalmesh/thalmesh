using Thalmesh.Hub.Config;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Service;

/// <summary>
/// Brings the hub in line with the rosters. Each pass renders the server config from every scope's valid roster,
/// writes it atomically and reloads the running server when the config differs from what was last applied (always
/// on the first pass; never a restart). A reload leaves live leaf links with their old rights, so when it took a user
/// away or changed one's rights, the pass closes every leaf link of the scope accounts: valid nodes reconnect within
/// seconds (MAIL keeps their mail), a revoked one is refused. It then creates the consumers of valid nodes and roles,
/// deletes those of nodes that are gone, and purges a mailbox only when a counted revocation names it, so a node that
/// is merely not valid right now keeps its mail. A scope whose roster turns unusable keeps its last good roster and
/// does not hold up the others; until every scope has had one usable roster, the current config stays. A failed
/// reload or kick is redone by the next pass, and the first pass of a process always closes the leaf links once.
/// </summary>
public sealed class HubReconciler
{
    private readonly IRosterSource source;
    private readonly HubSettings settings;
    private readonly string confPath;
    private readonly IServerReloader reloader;
    private readonly IReadOnlyDictionary<string, MailStore> mail;
    private readonly ILeafKicker kicker;
    private readonly Dictionary<string, RosterSnapshot> lastGood = [];
    private readonly IConfigLoadTime loadTime;
    private readonly IConfigChecker checker;
    private readonly HashSet<string> purged = new(StringComparer.Ordinal);
    private readonly HashSet<string> listed = [];
    private readonly HashSet<string> dropped = [];
    private readonly HashSet<string> pendingKicks;
    private string? applied;

    /// <summary>Creates a reconciler; mail holds the MailStore of each scope in the settings.</summary>
    public HubReconciler(
        IRosterSource source,
        HubSettings settings,
        string confPath,
        IServerReloader reloader,
        IReadOnlyDictionary<string, MailStore> mail,
        ILeafKicker kicker,
        IConfigLoadTime loadTime,
        IConfigChecker checker)
    {
        this.loadTime = loadTime;
        this.checker = checker;

        // A previous process may have written a config without reloading or kicking: the first pass reloads and
        // kicks every scope once, which costs each leaf one reconnect within seconds per service start.
        pendingKicks = settings.Scopes.Select(s => s.Scope).ToHashSet(StringComparer.Ordinal);
        this.source = source;
        this.settings = settings;
        this.confPath = confPath;
        this.reloader = reloader;
        this.mail = mail;
        this.kicker = kicker;
    }

    /// <summary>Runs one pass and reports what it changed.</summary>
    public async Task<ReconcileResult> ReconcileAsync(CancellationToken ct = default)
    {
        var problems = new List<string>();
        var snapshots = await SnapshotsAsync(problems, ct);
        var carried = settings.Scopes.ToList();
        if (carried.Count == 0 || carried.Any(s => !snapshots.ContainsKey(s.Scope)))
        {
            // Rendering without a scope would drop its accounts from the running server, its service users included.
            throw new RosterIncompleteException(
                "not every scope has had a usable roster yet; keeping the current config. " + string.Join("; ", problems));
        }

        var rendered = DropSharedUsers(carried.Select(s => snapshots[s.Scope]).ToList(), problems);
        var text = HubConfigRenderer.Render(rendered, settings with { Scopes = carried });
        var changed = await ApplyAsync(text, carried, ct);
        var kicked = 0;
        foreach (var scope in pendingKicks.Where(k => carried.Any(c => c.Scope == k)).ToList())
        {
            kicked += await kicker.KickScopeLeafsAsync(scope, ct);
            pendingKicks.Remove(scope);
        }

        var removed = new List<string>();
        foreach (var sc in carried)
        {
            removed.AddRange(await SyncConsumersAsync(snapshots[sc.Scope], ct));
        }

        return new ReconcileResult(changed, removed, kicked, problems);
    }

    private async Task<Dictionary<string, RosterSnapshot>> SnapshotsAsync(List<string> problems, CancellationToken ct)
    {
        var result = new Dictionary<string, RosterSnapshot>();
        foreach (var sc in settings.Scopes)
        {
            try
            {
                var snap = await source.SnapshotAsync(sc.Scope, ct);
                RosterValidation.Validate(snap);
                if (listed.Contains(sc.Scope) && !snap.Hubs.Contains(sc.Node))
                {
                    // Once listed, now dropped from the ScopeRecord: fail closed. The scope keeps its accounts (the
                    // server's domain cannot change on a reload) but only this hub's own users; everyone else is
                    // refused and kicked, consumers go, mail stays.
                    dropped.Add(sc.Scope);
                    problems.Add($"scope {sc.Scope}: this hub was dropped from the scope's hub list; closed to all users");
                    result[sc.Scope] = Closed(lastGood[sc.Scope], sc.Node);
                    continue;
                }

                if (snap.HubIndex(sc.Node) < 0)
                {
                    throw new InvalidDataException($"the roster does not (yet) name node {sc.Node} as a valid hub");
                }

                listed.Add(sc.Scope);
                dropped.Remove(sc.Scope);
                lastGood[sc.Scope] = snap;
            }
            catch (InvalidDataException e)
            {
                var keep = lastGood.ContainsKey(sc.Scope) ? "keeping its last good roster" : "not carried yet";
                problems.Add($"scope {sc.Scope}: {e.Message}; {keep}");
            }

            if (!result.ContainsKey(sc.Scope) && lastGood.TryGetValue(sc.Scope, out var good))
            {
                result[sc.Scope] = dropped.Contains(sc.Scope) ? Closed(good, sc.Node) : good;
            }
        }

        return result;
    }

    // One nkey, one user on the whole host: a record whose nkey is a hub service key or already a user of an earlier
    // scope is left out and reported, rather than writing a config the server refuses.
    private List<RosterSnapshot> DropSharedUsers(List<RosterSnapshot> snapshots, List<string> problems)
    {
        var seen = settings.Scopes.SelectMany(s => new[] { s.ServiceUser, s.StateUser }).Append(settings.SystemUser).ToHashSet(StringComparer.Ordinal);
        var result = new List<RosterSnapshot>();
        foreach (var snap in snapshots)
        {
            var nodes = snap.Nodes.Where(n => Keep(n.NKey, $"node {n.Id}") && (n.PeerNatsUser is null || Keep(n.PeerNatsUser, $"peer user of {n.Id}"))).ToList();
            var admins = snap.Admins.Where(a => Keep(a.NatsUser, $"admin {a.KeyId}")).ToList();
            result.Add(snap with { Nodes = nodes, Admins = admins });

            bool Keep(string nkey, string what)
            {
                if (seen.Add(nkey))
                {
                    return true;
                }

                problems.Add($"scope {snap.Scope}: {what} left out, its nkey is already a user on this hub");
                return false;
            }
        }

        return result;
    }

    private static RosterSnapshot Closed(RosterSnapshot last, string node) => last with
    {
        Nodes = last.Nodes.Where(n => n.Id == node).ToList(),
        Admins = [],
        Hubs = [node],
        RevokedMail = new Dictionary<string, string>(),
    };

    // Writes and reloads when the text differs from what was last applied, and waits until the server has loaded it
    // (its config_load_time moved on). Scopes whose users lost rights get a pending kick that clears only on success.
    private async Task<bool> ApplyAsync(string text, IReadOnlyList<ScopeSettings> carried, CancellationToken ct)
    {
        if (text == applied)
        {
            return false;
        }

        var before = applied ?? (File.Exists(confPath) ? await File.ReadAllTextAsync(confPath, ct) : "");
        var loadedBefore = await loadTime.GetAsync(ct);
        var check = confPath + ".check";
        await ConfigFile.WriteAtomicAsync(check, text, ct);
        await checker.CheckAsync(check, ct);
        await ConfigFile.WriteAtomicAsync(confPath, text, ct);
        await reloader.ReloadAsync(ct);
        await WaitLoadedAsync(loadedBefore, ct);
        foreach (var sc in carried)
        {
            await mail[sc.Scope].WaitReadyAsync(TimeSpan.FromSeconds(10), ct);
        }

        pendingKicks.UnionWith(ConfUsers.ChangedAccounts(before, text));
        applied = text;
        return true;
    }

    private async Task WaitLoadedAsync(DateTimeOffset before, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (await loadTime.GetAsync(ct) <= before)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException("the hub server did not load the new config within 10 s");
            }

            await Task.Delay(50, ct);
        }
    }

    private async Task<List<string>> SyncConsumersAsync(RosterSnapshot s, CancellationToken ct)
    {
        var store = mail[s.Scope];
        var wantMailboxes = s.Nodes.Select(n => n.Mailbox).ToHashSet(StringComparer.Ordinal);
        var wantRoles = s.Nodes.SelectMany(n => n.Roles).ToHashSet(StringComparer.Ordinal);
        foreach (var mb in wantMailboxes)
        {
            await store.EnsureMailboxConsumerAsync(mb, ct);
        }

        foreach (var role in wantRoles)
        {
            await store.EnsureRoleConsumerAsync(role, ct);
        }

        var removed = new List<string>();
        // Remembered per node and identity key (1.8): a re-enrolled node whose new key is revoked later is dropped again.
        foreach (var (mb, tag) in s.RevokedMail.Where(m => !wantMailboxes.Contains(m.Key) && !purged.Contains(s.Scope + "/" + m.Value)).ToList())
        {
            // A revoked node's mail goes even when its consumer went earlier (it was invalid for a while before).
            await store.RemoveMailboxAsync(mb, ct);
            purged.Add(s.Scope + "/" + tag);
            removed.Add($"{s.Scope}/{MailNames.MailboxConsumer(mb)}");
        }

        foreach (var name in await store.ConsumerNamesAsync(ct))
        {
            var isMailbox = name.StartsWith("mb-", StringComparison.Ordinal) && !wantMailboxes.Contains(name[3..]);
            var isRole = name.StartsWith("role-", StringComparison.Ordinal) && !wantRoles.Contains(name[5..]);
            if (isMailbox && s.RevokedMail.ContainsKey(name[3..]))
            {
                await store.RemoveMailboxAsync(name[3..], ct);
            }
            else if (isMailbox || isRole)
            {
                await store.DeleteConsumerAsync(name, ct);
            }

            if (isMailbox || isRole)
            {
                removed.Add($"{s.Scope}/{name}");
            }
        }

        return removed;
    }
}
