using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// The leases of one role as this node has seen them: those at the highest epoch ever seen (one per holder), and those
/// that counted at the last look. Not thread-safe; <see cref="LeaseBook"/> guards it.
/// </summary>
internal sealed class RoleMemory
{
    /// <summary>How long a lease stands without a renewal (contracts 3.3).</summary>
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    /// <summary>How far a holder's clock may be ahead of this node's.</summary>
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    private IReadOnlyList<SeenLease> current = [];

    /// <summary>The leases at the highest epoch ever seen, one per holder.</summary>
    public IReadOnlyList<SeenLease> Highest { get; private set; } = [];

    /// <summary>
    /// Takes in what a hub answered. The highest lease ever seen counts beside the answer while it is younger than 10
    /// minutes, so a hub that is behind cannot bring back an older holder. Returns true when Highest changed.
    /// </summary>
    public bool Observe(SeenLease? answer, ScopeRoster roster, long nowMs)
    {
        var remembered = Highest.Where(l => l.Stands(roster)).ToList();
        current = Top([.. remembered.Where(l => Age(l, nowMs) < Life), .. Only(answer)]);
        var next = Top([.. remembered, .. Only(answer)]);
        var changed = !next.SequenceEqual(Highest);
        Highest = next;
        return changed;
    }

    /// <summary>Puts back a lease stored before a restart.</summary>
    public void Restore(SeenLease lease) => current = Highest = Top([.. Highest, lease]);

    /// <summary>Who holds the role by the last look, judged with the roster and the time of now.</summary>
    public LeaseVerdict Judge(ScopeRoster roster, long nowMs)
    {
        var top = Top([.. current.Where(l => l.Stands(roster))]);
        if (top.Count == 0)
        {
            return new LeaseVerdict(RoleLeaseState.None, null, 0);
        }

        if (top.Count > 1)
        {
            return new LeaseVerdict(RoleLeaseState.Contested, null, top[0].Epoch);
        }

        var age = Age(top[0], nowMs);
        return age < -Skew
            ? LeaseVerdict.Unknown // this clock or the holder's is wrong: nobody can say how old the lease is
            : new LeaseVerdict(age < Life ? RoleLeaseState.Held : RoleLeaseState.Expired, top[0], top[0].Epoch);
    }

    private static TimeSpan Age(SeenLease lease, long nowMs) => TimeSpan.FromMilliseconds((double)nowMs - lease.RenewedAtMs);

    private static SeenLease[] Only(SeenLease? lease) => lease is null ? [] : [lease];

    // The leases at the highest epoch, the latest renewal of each holder.
    private static List<SeenLease> Top(List<SeenLease> leases)
    {
        var epoch = leases.Count == 0 ? 0 : leases.Max(l => l.Epoch);
        return [.. leases
            .Where(l => l.Epoch == epoch)
            .GroupBy(l => l.Holder, StringComparer.Ordinal)
            .Select(g => g.MaxBy(l => l.RenewedAtMs)!)
            .OrderBy(l => l.Holder, StringComparer.Ordinal)];
    }
}
