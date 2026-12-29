namespace Thalmesh.Hub.Roster;

/// <summary>
/// Gives the current valid roster of a scope. The identity component's verified roster implements it once it lands;
/// <see cref="FileRosterSource"/> reads JSON snapshots meanwhile and serves the bootstrap config before the ROSTER
/// bucket exists.
/// </summary>
public interface IRosterSource
{
    /// <summary>The scope's valid roster now.</summary>
    Task<RosterSnapshot> SnapshotAsync(string scope, CancellationToken ct = default);
}
