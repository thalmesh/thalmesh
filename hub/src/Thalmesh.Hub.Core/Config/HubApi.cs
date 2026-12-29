namespace Thalmesh.Hub.Config;

/// <summary>
/// Subjects of the hub service API in a scope account. Nodes, apps and admins reach ROSTER and LEASE only through
/// these; the buckets themselves live in the hub-only account.
/// </summary>
public static class HubApi
{
    /// <summary>The queue group every hub service instance serves in.</summary>
    public const string QueueGroup = "hub";

    /// <summary>Submit a SignedRecord to ROSTER.</summary>
    public static string RosterPut(string scope) => $"{scope}.hub.roster.put";

    /// <summary>Read the scope's current roster records, paged.</summary>
    public static string RosterGet(string scope) => $"{scope}.hub.roster.get";

    /// <summary>Where the hub publishes each newly stored record.</summary>
    public static string RosterWatch(string scope) => $"{scope}.hub.roster.watch";

    /// <summary>Submit a signed LeaseRecord.</summary>
    public static string LeasePut(string scope) => $"{scope}.hub.lease.put";

    /// <summary>Read the current lease of a role.</summary>
    public static string LeaseGet(string scope) => $"{scope}.hub.lease.get";

    /// <summary>The request subjects users may publish to.</summary>
    public static string[] Requests(string scope) =>
        [RosterPut(scope), RosterGet(scope), LeasePut(scope), LeaseGet(scope)];
}
