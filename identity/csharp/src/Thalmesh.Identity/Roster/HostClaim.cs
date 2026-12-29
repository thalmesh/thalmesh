namespace Thalmesh.Identity.Roster;

/// <summary>The scheduler claim the roster holds for one host (SPEC.md 2.1, C1-C4).</summary>
/// <param name="HostNode">The host's node id.</param>
/// <param name="SchedulerRole">The one role the host follows; empty: none, by the claim or by a conflict.</param>
/// <param name="Epoch">The claim's epoch.</param>
/// <param name="Conflict">
/// Valid claims at this epoch, the highest, name different roles. The host follows none until a higher epoch.
/// </param>
public sealed record HostClaim(string HostNode, string SchedulerRole, ulong Epoch, bool Conflict);
