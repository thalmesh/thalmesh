using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// The leases of one role as this node has seen them: those at the highest epoch ever seen (one per holder), and those
/// that counted at the last look. Not thread-safe; <see cref="LeaseBook"/> guards it.
/// </summary>
internal sealed class RoleMemory
{
    // How long a lease stands without a renewal, and how far a holder's clock may be ahead of this node's
    // (contracts 3.3). Compared as doubles: the renewal time comes from another node and may be any number.
    private const double LifeMs = 10 * 60 * 1000;
    private const double SkewMs = 2 * 60 * 1000;

    private IReadOnlyList<SeenLease> current = [];

    /// <summary>The leases at the highest epoch ever seen, one per holder; void ones are left out.</summary>
    public IReadOnlyList<SeenLease> Highest { get; private set; } = [];

    /// <summary>The highest epoch ever seen in a lease that verified, also when that lease is void now.</summary>
    public ulong Floor { get; private set; }

    /// <summary>Highest or Floor changed since they were last written to the bucket.</summary>
    public bool Unsaved { get; set; }

    /// <summary>One look at a time takes its answer in and writes it.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>
    /// Takes in what a hub answered. The highest lease ever seen counts beside the answer while it is younger than 10
    /// minutes, so a hub that is behind cannot bring back an older holder. A lease from the future is judged, but not
    /// remembered: it would count until that time comes.
    /// </summary>
    public void Observe(SeenLease? answer, ScopeRoster roster, long nowMs)
    {
        var remembered = Highest.Where(l => l.Stands(roster)).ToList();
        current = Top([.. remembered.Where(l => Age(l, nowMs) is >= -SkewMs and < LifeMs), .. Only(answer)]);
        var kept = answer is not null && Age(answer, nowMs) >= -SkewMs ? answer : null;
        var next = Top([.. remembered, .. Only(kept)]);
        var floor = Math.Max(Floor, kept?.Epoch ?? 0);
        Unsaved |= floor != Floor || !next.SequenceEqual(Highest);
        Highest = next;
        Floor = floor;
    }

    /// <summary>Puts back what was stored before a restart.</summary>
    public void Restore(IEnumerable<SeenLease> leases, ulong floor)
    {
        current = Highest = Top([.. leases]);
        Floor = floor;
    }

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
        return age < -SkewMs
            ? LeaseVerdict.Unknown // this clock or the holder's is wrong: nobody can say how old the lease is
            : new LeaseVerdict(age < LifeMs ? RoleLeaseState.Held : RoleLeaseState.Expired, top[0], top[0].Epoch);
    }

    private static double Age(SeenLease lease, long nowMs) => (double)nowMs - lease.RenewedAtMs;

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
