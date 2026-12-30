using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// Keeps a scope's roster copy current from the hub (contracts 1.5, 3.3): a full get at start and every
/// <see cref="RefreshEvery"/>, the watch subject in between. After every change it reloads the verified roster and
/// reports what changed: a node with a new epoch key (its sign of life), and every node that has no valid NodeRecord
/// and whose latest NodeRecord from a valid admin names an identity key with a counting revocation, also when that
/// happened before this agent started (contracts 1.8). A node that leaves the roster for any other reason (a
/// conflicting claim, say) keeps its mail. A full get is verified and stored chunk by chunk as it arrives, and a
/// reload follows whenever anything was stored, also when the get failed midway. The first apply always reloads; the
/// watch and the refresh apply their changes one at a time.
/// </summary>
public sealed class RosterSync(string scope, IHubRoster hub, RosterCopy copy, IdentityRosters rosters, IRosterEvents events)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HashSet<(string Node, KeyId Key)> swept = [];
    private bool loaded;

    /// <summary>How often the whole roster is fetched again, to catch what the watch missed.</summary>
    public TimeSpan RefreshEvery { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Fetches the whole roster once, storing each chunk as it arrives, and applies it; returns the changes made. The
    /// scope's claims count as known after a fetch that completed, brought a ScopeRecord (every hub in order holds one,
    /// so without it the hub's store is empty or new) and left no valid record unstored.
    /// </summary>
    public Task<int> RefreshAsync(CancellationToken ct)
    {
        var scopeSeen = false;
        return ApplyAsync(Chunks(), ct, whole: () => scopeSeen);

        async IAsyncEnumerable<IReadOnlyList<SignedRecord>> Chunks()
        {
            await foreach (var chunk in hub.GetAsync(ct))
            {
                scopeSeen |= chunk.Any(r => r.Type == RecordType.Scope);
                yield return chunk;
            }
        }
    }

    /// <summary>Follows the watch subject until it ends or fails (the supervisor restarts it).</summary>
    public async Task WatchAsync(CancellationToken ct)
    {
        await foreach (var record in hub.WatchAsync(ct))
        {
            await ApplyAsync(One(record), ct);
        }
    }

    /// <summary>Reloads after a record this node stored itself (its own epoch key).</summary>
    public Task ReloadAsync(CancellationToken ct) => ApplyAsync(One(null), ct, force: true);

    private static async IAsyncEnumerable<IReadOnlyList<SignedRecord>> One(SignedRecord? record)
    {
        await Task.CompletedTask;
        yield return record is null ? [] : [record];
    }

    // Stores every chunk, then reloads whenever anything was stored, also when fetching a later chunk failed (the
    // error still ends the apply, after the reload). A valid record that could not be stored makes the claims unknown,
    // because the copy may now show a claim that was replaced; only the next whole fetch (whole) makes them known again.
    private async Task<int> ApplyAsync(IAsyncEnumerable<IReadOnlyList<SignedRecord>> chunks, CancellationToken ct, bool force = false, Func<bool>? whole = null)
    {
        await gate.WaitAsync(ct);
        try
        {
            var stored = 0;
            var unstored = copy.Unstored(scope);
            try
            {
                await foreach (var chunk in chunks.WithCancellation(ct))
                {
                    stored += await copy.OfferAsync(scope, chunk, ct);
                }
            }
            finally
            {
                if (copy.Unstored(scope) != unstored)
                {
                    rosters.SetClaimsKnown(scope, false);
                }

                if (stored > 0 || force || !loaded)
                {
                    await ReloadLockedAsync();
                }
            }

            if (whole?.Invoke() == true && copy.Unstored(scope) == unstored)
            {
                rosters.SetClaimsKnown(scope, true);
            }

            return stored;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ReloadLockedAsync()
    {
        loaded = true;
        var before = Snapshot(rosters.Verified(scope));
        rosters.Reload(scope);
        await ReportAsync(before, rosters.Verified(scope));
    }

    private async Task ReportAsync(Dictionary<string, (KeyId Identity, string? Epoch)> before, ScopeRoster? after)
    {
        var now = Snapshot(after);
        foreach (var (node, (_, epoch)) in now)
        {
            if (before.TryGetValue(node, out var old) && old.Epoch != epoch && epoch is not null)
            {
                await events.SignOfLifeAsync(scope, node);
            }
        }

        await SweepAsync(after);
    }

    // Mail to a node whose identity key is revoked is dropped (contracts 1.8), keyed by identity key, never by a
    // revocation's node_id field: a node counts as revoked when evaluation has no valid NodeRecord for it and a
    // counting revocation hits the identity key of its latest NodeRecord (newest enrolled_at, ties by key) among those
    // signed by an admin valid in the evaluated roster: a record from a revoked or rogue signer never decides it. It
    // holds whether the revocation came with this change, after the node left for another reason, or while the agent
    // was down. The outbox learns the whole set first (mail added later is dropped as it comes), then each
    // (node, key) is swept once.
    private async Task SweepAsync(ScopeRoster? roster)
    {
        if (roster is null)
        {
            return;
        }

        var revoked = LatestKeys(roster).Where(n => !roster.TryGetNode(n.Key, out _) && roster.IsRevoked(n.Value)).ToList();
        await events.RevokedNowAsync(scope, revoked.Select(n => n.Key).ToHashSet(StringComparer.Ordinal));
        foreach (var (node, key) in revoked)
        {
            if (swept.Add((node, key)))
            {
                await events.RemovedAsync(scope, node);
            }
        }
    }

    // Per node id, the identity key of its latest NodeRecord signed by an admin that is valid in roster.
    private Dictionary<string, KeyId> LatestKeys(ScopeRoster roster) => copy.Records(scope)
        .Where(r => r.Type == RecordType.Node && r.Signature is not null
            && KeyId.TryFromBytes(r.Signature.KeyId.Span, out var signer) && roster.IsAdmin(signer))
        .Select(r => NodeRecord.Parser.ParseFrom(r.Record))
        .GroupBy(n => n.NodeId, StringComparer.Ordinal)
        .Select(g => g.OrderByDescending(n => n.EnrolledAtUnixMs).ThenBy(n => Convert.ToHexStringLower(n.IdentityPublicKey.Span), StringComparer.Ordinal).First())
        .Select(n => (n.NodeId, Key: IdentityPublicKey.TryParse(n.IdentityPublicKey.Span, out var k) ? k.KeyId : (KeyId?)null))
        .Where(n => n.Key is not null)
        .ToDictionary(n => n.NodeId, n => n.Key!.Value, StringComparer.Ordinal);

    // Each valid node: its identity key id and the hex id of its current epoch key.
    private static Dictionary<string, (KeyId Identity, string? Epoch)> Snapshot(ScopeRoster? roster) =>
        roster is null
            ? []
            : roster.Nodes().ToDictionary(
                n => n.Record.NodeId,
                n => (n.KeyId, roster.TryGetCurrentEpochKey(n.Record.NodeId, out var k) ? Convert.ToHexStringLower(k.EpochKeyId.Span) : null),
                StringComparer.Ordinal);
}
