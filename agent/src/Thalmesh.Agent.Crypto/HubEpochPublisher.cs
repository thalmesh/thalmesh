using Thalmesh.Identity.Epoch;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// Publishes this node's EpochKeyRecords through the hub roster API (contracts 1.3 step 3) and into its own roster
/// copy. The library calls it synchronously from the rotation; a failed hub put throws, and the rotation retries. A
/// failed write to the own copy is logged and counted by the copy, not thrown (the hub's watch or the next refresh
/// brings the record back); running past the timeout throws OperationCanceledException, like a failed put.
/// </summary>
public sealed class HubEpochPublisher(string scope, IHubRoster hub, RosterCopy copy, TimeSpan timeout, Func<CancellationToken, Task>? reload = null) : IEpochPublisher
{
    /// <inheritdoc/>
    public void PublishEpochKey(SignedRecord record)
    {
        using var cts = new CancellationTokenSource(timeout);
        hub.PutAsync(record, cts.Token).GetAwaiter().GetResult();
        if (copy.OfferAsync(scope, [record], cts.Token).GetAwaiter().GetResult() > 0 && reload is not null)
        {
            reload(cts.Token).GetAwaiter().GetResult();
        }
    }
}
