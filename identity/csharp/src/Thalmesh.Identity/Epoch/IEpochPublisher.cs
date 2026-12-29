using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Epoch;

/// <summary>
/// Writes a record to the scope's ROSTER bucket (key epoch.&lt;node id&gt;) on every hub it can reach. It is
/// the boundary to the node agent and the app; a failed publish throws.
/// </summary>
public interface IEpochPublisher
{
    /// <summary>Puts the record; the put is idempotent.</summary>
    void PublishEpochKey(SignedRecord record);
}
