namespace Thalmesh.Agent.Identity;

/// <summary>
/// Which scheduler role a host follows by the evaluated roster. SchedulerRole is empty when it follows none, by the
/// claim or because valid claims at its highest epoch differ (Conflict).
/// </summary>
public sealed record RosterClaim(string HostNode, string SchedulerRole, ulong Epoch, bool Conflict);
