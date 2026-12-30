namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// Watches each scope's leaf and brings it back to the preferred hub (contracts 3.1). NATS leafs never move back to
/// the first URL by themselves. At start the full config is written and reloaded (and retried until that worked).
/// When a scope has been off its preferred hub for Settle and the preferred hub's leaf port answers a probe, the
/// monitor writes the same full ordered list in its other spelling and reloads: nats-server replaces the remote,
/// which connects to the first URL, so a fail-back costs one disconnect and leaves nothing to restore. Failed attempts
/// back off exponentially. Every move of a scope to another hub, and the first observation after a start, is
/// reported so the outbox can replay; a leaf that was down and is back on the same hub is reported as linkBack, so mail
/// held by the outage goes out at once (at most once per LinkBackEvery per scope; one inside that window is reported at its end).
/// </summary>
public sealed class FailBackMonitor(NodeConfigFile config, ILeafStatus leafs, IHubProbe probe, IServerReloader reloader, TimeProvider clock, Action<string> hubChanged, FailBackOptions? options = null, Action<string>? warn = null, Action<string>? linkBack = null)
{
    private readonly FailBackOptions opts = options ?? new FailBackOptions();
    private readonly Lock gate = new();
    private readonly Dictionary<string, int> current = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> lastHub = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ServerId, ulong Id)> lastLink = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> away = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Failures, DateTimeOffset NotBefore)> backoff = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> wonAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> unmatched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> linkBackAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> linkBackPending = new(StringComparer.Ordinal);
    private readonly HubMatcher matcher = new(clock);
    private bool configPending = true;
    private DateTimeOffset? configWrittenAt;
    private (int Attempts, int Succeeded) totals;

    /// <summary>Fail-back attempts made, and how many brought the leaf back.</summary>
    public (int Attempts, int Succeeded) Totals
    {
        get
        {
            lock (gate)
            {
                return totals;
            }
        }
    }

    /// <summary>When this agent first wrote the config and signalled the reload; null before that.</summary>
    public DateTimeOffset? ConfigWrittenAt
    {
        get
        {
            lock (gate)
            {
                return configWrittenAt;
            }
        }
    }

    /// <summary>Times a scope's leaf was up but matched none of its hub URLs.</summary>
    public int UnmatchedLeafs { get; private set; }

    /// <summary>Index of the hub URL a scope's leaf is on (0 is preferred), or -1 when none.</summary>
    public int ConnectedHub(string scope)
    {
        lock (gate)
        {
            return current.GetValueOrDefault(scope, -1);
        }
    }

    /// <summary>Checks until cancelled; the first check writes and reloads the full config.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        config.LoadSpellings();
        using var timer = new PeriodicTimer(opts.CheckEvery, clock);
        do
        {
            await CheckAsync(ct);
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>One check of every scope.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        if (configPending && !await ApplyConfigAsync(config.WriteAsync))
        {
            return;
        }

        var links = await leafs.GetAsync(ct);
        foreach (var scope in config.Settings.Scopes)
        {
            var (hub, link) = matcher.Find(scope, links);
            WarnIfUnmatched(scope.Scope, hub, links);
            Observe(scope.Scope, hub, link);
            await MaybeFailBackAsync(scope, hub, ct);
        }
    }

    private void Observe(string scope, int hub, LeafLink? link)
    {
        bool changed;
        bool back;
        lock (gate)
        {
            back = hub >= 0 && current.GetValueOrDefault(scope, -1) < 0;
            current[scope] = hub;
            changed = hub >= 0 && (!lastHub.TryGetValue(scope, out var last) || last != hub);
            if (changed)
            {
                linkBackPending.Remove(scope);
            }

            // The same hub under another connection identity is a link back too, even when the leaf was down and up again
            // between two checks (every redial is a new connection id).
            var identity = link is null ? default : (link.ServerId, link.Id);
            var redialed = link is not null && lastLink.TryGetValue(scope, out var before) && before != identity;
            back = !changed && hub >= 0 && (back || redialed || linkBackPending.Contains(scope)) && LinkBackDue(scope);
            if (hub >= 0)
            {
                lastHub[scope] = hub;
                lastLink[scope] = identity;
            }
        }

        if (changed)
        {
            hubChanged(scope);
        }
        else if (back)
        {
            linkBack?.Invoke(scope);
        }
    }

    // Called under gate: a link back is reported at most once per LinkBackEvery for each scope. One that comes sooner
    // is kept and reported once the window is over and the leaf is up, so a flapping leaf costs one report per window
    // and the last link back is never lost.
    private bool LinkBackDue(string scope)
    {
        var now = clock.GetUtcNow();
        if (linkBackAt.TryGetValue(scope, out var at) && now - at < opts.LinkBackEvery)
        {
            linkBackPending.Add(scope);
            return false;
        }

        linkBackPending.Remove(scope);
        linkBackAt[scope] = now;
        return true;
    }

    private async Task MaybeFailBackAsync(NodeScopeLink scope, int hub, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (hub == 0 || scope.HubLeafUrls.Count < 2)
        {
            away.Remove(scope.Scope);
            ForgetBackoffOnceSettled(scope.Scope, now);
            return;
        }

        if (wonAt.Remove(scope.Scope))
        {
            // The preferred hub took the leaf and dropped it before MinStay: that attempt failed after all.
            var (lost, _) = backoff.GetValueOrDefault(scope.Scope);
            backoff[scope.Scope] = (lost + 1, now + opts.CoolDown(lost + 1));
        }

        if (!away.TryGetValue(scope.Scope, out var since))
        {
            away[scope.Scope] = now;
            return;
        }

        var (failures, notBefore) = backoff.GetValueOrDefault(scope.Scope);
        if (now - since < opts.Settle || now < notBefore || !await probe.ReachableAsync(scope.HubLeafUrls[0], ct))
        {
            return;
        }

        bool ok;
        try
        {
            ok = await AttemptAsync(scope, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            ok = false;
        }

        // A success counts only once the leaf has stayed on the preferred hub for MinStay; until then the failures
        // so far are kept.
        failures = ok ? failures : failures + 1;
        backoff[scope.Scope] = (failures, clock.GetUtcNow() + opts.CoolDown(ok ? 0 : failures));
        away[scope.Scope] = clock.GetUtcNow();
        if (ok)
        {
            wonAt[scope.Scope] = clock.GetUtcNow();
        }
    }

    private void ForgetBackoffOnceSettled(string scope, DateTimeOffset now)
    {
        if (!wonAt.TryGetValue(scope, out var won) || now - won >= opts.MinStay)
        {
            wonAt.Remove(scope);
            backoff.Remove(scope);
        }
    }

    // A leaf is up in the scope's account but on none of its hub URLs (NAT, split DNS, a hub that advertises another
    // address): fail-back cannot tell where it is. Warned once until it matches again.
    private void WarnIfUnmatched(string scope, int hub, IReadOnlyList<LeafLink> links)
    {
        var up = links.FirstOrDefault(l => l.Account == scope);
        if (hub >= 0 || up is null)
        {
            unmatched.Remove(scope);
            return;
        }

        if (unmatched.Add(scope))
        {
            lock (gate)
            {
                UnmatchedLeafs++;
            }

            warn?.Invoke("leaf of scope " + scope + " is up to " + up.Ip + ":" + up.Port + ", which matches none of its hub URLs");
        }
    }

    // Flips the scope's spelling and reloads, then waits for the leaf to come up on the preferred hub.
    private async Task<bool> AttemptAsync(NodeScopeLink scope, CancellationToken ct)
    {
        var ok = false;
        try
        {
            if (await ApplyConfigAsync(() => config.FlipAsync(scope.Scope)))
            {
                for (var i = 0; i < opts.AttemptPolls && !ok; i++)
                {
                    await Task.Delay(opts.PollEvery, clock, ct);
                    ok = matcher.IndexOf(scope, await leafs.GetAsync(ct)) == 0;
                }
            }
        }
        finally
        {
            lock (gate)
            {
                totals = (totals.Attempts + 1, totals.Succeeded + (ok ? 1 : 0));
            }
        }

        return ok;
    }

    // Writes and reloads, never on a cancellable token. A failure leaves the config pending: the next check writes and
    // reloads the full config again before anything else, until that works.
    private async Task<bool> ApplyConfigAsync(Func<Task> write)
    {
        try
        {
            configPending = true;
            await write();
            var written = clock.GetUtcNow();
            await reloader.ReloadAsync(CancellationToken.None);
            configPending = false;
            lock (gate)
            {
                configWrittenAt ??= written;
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return false;
        }
    }
}
