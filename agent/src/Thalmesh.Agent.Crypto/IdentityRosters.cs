using Thalmesh.Agent.Identity;
using Thalmesh.Identity.Roster;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The verified rosters of this node's scopes (contracts 1.4, 1.5). Each reload loads the source's records through
/// step 3's verifier against the pinned root; only what verifies is used, the rest is reported. A reload swaps the
/// whole roster at once, so readers always see one consistent roster. roleHolder names the node that holds a role by
/// its lease; without it nobody holds any.
/// </summary>
public sealed class IdentityRosters(IReadOnlyList<RosterScope> scopes, IRosterSource source, TimeProvider clock, Func<ScopeRoster, string, string?>? roleHolder = null) : IRosters
{
    private readonly Dictionary<string, RosterScope> byScope = scopes.ToDictionary(s => s.Root.Scope, StringComparer.Ordinal);
    private readonly Dictionary<string, ScopeRoster> verified = new(StringComparer.Ordinal);
    private readonly HashSet<string> claimsKnown = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly Dictionary<string, Lock> reloadGates = scopes.ToDictionary(s => s.Root.Scope, _ => new Lock(), StringComparer.Ordinal);

    /// <summary>Loads every scope's roster from the source; returns the records rejected, per scope.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Rejected>> ReloadAll() =>
        byScope.Keys.ToDictionary(s => s, Reload, StringComparer.Ordinal);

    /// <summary>
    /// Loads one scope's roster from the source and swaps it in; returns the records rejected. Reading the source,
    /// loading and swapping happen under one lock per scope, so a reload that read the source earlier can never
    /// finish after one that read it later.
    /// </summary>
    public IReadOnlyList<Rejected> Reload(string scope)
    {
        lock (reloadGates[scope])
        {
            var result = RosterLoader.Load(byScope[scope].Root, source.Records(scope), clock.GetUtcNow().ToUnixTimeMilliseconds());
            lock (gate)
            {
                verified[scope] = result.Roster;
            }

            return result.Rejected;
        }
    }

    /// <summary>The verified roster of a scope, or null before its first load or for a scope not configured.</summary>
    public ScopeRoster? Verified(string scope)
    {
        lock (gate)
        {
            return verified.GetValueOrDefault(scope);
        }
    }

    /// <inheritdoc/>
    public IScopeRoster? For(string scope)
    {
        // Both under one lock: a roster from before the full fetch must not count as complete.
        lock (gate)
        {
            return verified.TryGetValue(scope, out var roster)
                ? new IdentityScopeRoster(roster, byScope[scope].Self, claimsKnown.Contains(scope), roleHolder)
                : null;
        }
    }

    /// <summary>
    /// Sets whether the claims in scope's roster count as known: true once the roster was loaded from a source that holds
    /// everything a hub returned, false when the source could not take a record.
    /// </summary>
    public void SetClaimsKnown(string scope, bool known)
    {
        lock (gate)
        {
            if (known)
            {
                claimsKnown.Add(scope);
            }
            else
            {
                claimsKnown.Remove(scope);
            }
        }
    }
}
