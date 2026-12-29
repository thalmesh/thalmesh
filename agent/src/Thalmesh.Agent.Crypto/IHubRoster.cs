using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>The hub service's roster API of one scope (contracts 3.3).</summary>
public interface IHubRoster
{
    /// <summary>All current records of the scope, chunk by chunk as they arrive.</summary>
    IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync(CancellationToken ct);

    /// <summary>Submits a record; throws when the hub refuses it or does not answer.</summary>
    Task PutAsync(SignedRecord record, CancellationToken ct);

    /// <summary>Each record the hub stores from now on.</summary>
    IAsyncEnumerable<SignedRecord> WatchAsync(CancellationToken ct);
}
