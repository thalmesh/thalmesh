using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// Where a scope's signed roster records come from: a snapshot file now, the agent's ROSTER_&lt;scope&gt; copy of
/// the hub's roster later. Only storage; every record is verified by the loader.
/// </summary>
public interface IRosterSource
{
    /// <summary>All records the source holds for the scope.</summary>
    IReadOnlyList<SignedRecord> Records(string scope);
}
