using Google.Protobuf;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// What this node knows about the role leases of its scopes. It answers at once from the last look at a hub, and keeps
/// the highest lease it has seen per role in the bucket LEASES, so a restart does not forget it. A lease that cannot be
/// written is kept in memory and reported.
/// </summary>
public sealed class LeaseBook(IKvBucket bucket, TimeProvider clock, Action<string> warn)
{
    // The most epochs a hub lets a new lease go past the one it stores (contracts 3.3).
    private const ulong MaxCatchUp = 1024;

    private readonly Dictionary<(string Scope, string Role), RoleMemory> roles = [];
    private readonly Lock gate = new();
    private readonly SemaphoreSlim writes = new(1, 1);

    /// <summary>Reads back the stored leases of a scope; those that no longer verify are left out.</summary>
    public async Task LoadAsync(ScopeRoster roster, CancellationToken ct)
    {
        await foreach (var entry in bucket.EntriesAsync(roster.Scope + ".", ct))
        {
            var role = entry.Key[(roster.Scope.Length + 1)..];
            foreach (var record in Parse(entry.Value))
            {
                if (LeaseReply.Read(record.ToByteArray(), role, roster, []).Lease is { } lease)
                {
                    lock (gate)
                    {
                        Memory(roster.Scope, role).Restore(lease);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Takes in a hub's answer for a role. Returns who holds the role now and the epoch a new lease needs: above every
    /// lease seen, but no further past the hub's own than a hub accepts.
    /// </summary>
    public async Task<(LeaseVerdict Verdict, ulong NextEpoch)> ObserveAsync(string role, LeaseReply reply, ScopeRoster roster, CancellationToken ct)
    {
        await writes.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            bool changed;
            LeaseVerdict verdict;
            IReadOnlyList<SeenLease> highest;
            lock (gate)
            {
                var memory = Memory(roster.Scope, role);
                changed = memory.Observe(reply.Lease, roster, now);
                verdict = memory.Judge(roster, now);
                highest = memory.Highest;
            }

            if (changed)
            {
                await StoreAsync(roster.Scope + "." + role, highest, ct);
            }

            var top = highest.Count == 0 ? 0 : highest[0].Epoch;
            return (verdict, Math.Min(Math.Max(top, reply.Epoch) + 1, reply.Epoch + MaxCatchUp));
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>The node that holds role in the roster's scope as far as this node knows now, or null.</summary>
    public string? HolderOf(ScopeRoster roster, string role)
    {
        lock (gate)
        {
            return roles.TryGetValue((roster.Scope, role), out var memory)
                ? memory.Judge(roster, clock.GetUtcNow().ToUnixTimeMilliseconds()).Holder
                : null;
        }
    }

    private static IReadOnlyList<SignedRecord> Parse(byte[] value)
    {
        try
        {
            return RosterChunk.Parser.ParseFrom(value).Records;
        }
        catch (InvalidProtocolBufferException)
        {
            return [];
        }
    }

    private RoleMemory Memory(string scope, string role)
    {
        if (!roles.TryGetValue((scope, role), out var memory))
        {
            roles[(scope, role)] = memory = new RoleMemory();
        }

        return memory;
    }

    private async Task StoreAsync(string key, IReadOnlyList<SeenLease> leases, CancellationToken ct)
    {
        var value = new RosterChunk();
        value.Records.AddRange(leases.Select(l => l.Record));
        try
        {
            await bucket.PutAsync(key, value.ToByteArray(), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warn("lease " + key + " not stored, a restart would forget it: " + e.Message);
        }
    }
}
