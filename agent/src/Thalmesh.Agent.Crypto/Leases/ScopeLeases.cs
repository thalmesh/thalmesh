using Thalmesh.Identity.Roster;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>Reads the role leases of one scope from the hub into the <see cref="LeaseBook"/>.</summary>
public sealed class ScopeLeases(string scope, IHubLeases hub, LeaseBook book, IdentityRosters rosters, IRosterSource source)
{
    /// <summary>How often every role of the scope is looked up, for mail to roles and for pulling a role's mailbox.</summary>
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(20);

    /// <summary>The scope's hub lease API.</summary>
    public IHubLeases Hub => hub;

    /// <summary>The verified roster, or null before the first load.</summary>
    public ScopeRoster? Roster => rosters.Verified(scope);

    /// <summary>Asks a hub who holds role and takes the answer in; null when no hub answered or there is no roster.</summary>
    public async Task<(LeaseVerdict Verdict, ulong NextEpoch)?> LookAsync(string role, CancellationToken ct)
    {
        var reply = await hub.GetAsync(role, ct);
        if (reply is null || Roster is not { } roster)
        {
            return null;
        }

        return await book.ObserveAsync(role, LeaseReply.Read(reply, role, roster, source.Records(scope)), roster, ct);
    }

    /// <summary>Looks up every role that some valid node may hold; stops at the first one without an answer.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        foreach (var role in Roles())
        {
            if (await LookAsync(role, ct) is null)
            {
                return;
            }
        }
    }

    /// <summary>The roles that the scope's valid nodes may hold.</summary>
    public IReadOnlyList<string> Roles() =>
        [.. (Roster?.Nodes() ?? []).SelectMany(n => n.Record.RolesAllowed).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
