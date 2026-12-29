using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Tests.Service;

/// <summary>A roster source backed by a function, so a test can change the roster between passes.</summary>
internal sealed class DelegateRosterSource(Func<string, RosterSnapshot> get) : IRosterSource
{
    public Task<RosterSnapshot> SnapshotAsync(string scope, CancellationToken ct = default) => Task.FromResult(get(scope));
}
