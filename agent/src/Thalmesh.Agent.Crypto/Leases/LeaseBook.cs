using Google.Protobuf;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// What this node knows about the role leases of its scopes. It answers at once from the last look at a hub, and keeps
/// the highest lease it has seen per role in the bucket LEASES, so a restart does not forget it. A write that fails is
/// reported and made again at the next look.
/// </summary>
public sealed class LeaseBook(IKvBucket bucket, TimeProvider clock, Action<string> warn)
{
    // The most epochs a hub lets a new lease go past the one it stores (contracts 3.3).
    private const ulong MaxCatchUp = 1024;

    private readonly Dictionary<(string Scope, string Role), RoleMemory> roles = [];
    private readonly Lock gate = new();

    /// <summary>Reads back what is stored for a scope; leases that no longer verify are left out.</summary>
    public async Task LoadAsync(ScopeRoster roster, CancellationToken ct)
    {
        await foreach (var entry in bucket.EntriesAsync(roster.Scope + ".", ct))
        {
            var role = entry.Key[(roster.Scope.Length + 1)..];
            RosterChunk stored;
            try
            {
                stored = RosterChunk.Parser.ParseFrom(entry.Value);
            }
            catch (InvalidProtocolBufferException)
            {
                continue;
            }

            var leases = stored.Records.Select(r => LeaseReply.Read(r.ToByteArray(), role, roster).Lease).OfType<SeenLease>().ToList();
            lock (gate)
            {
                Memory(roster.Scope, role).Restore(leases, stored.Revision);
            }
        }
    }

    /// <summary>
    /// Takes in a hub's answer for a role. Returns who holds the role now and the epoch a new lease needs: above every
    /// lease seen, but no further past the hub's own than a hub accepts.
    /// </summary>
    public async Task<(LeaseVerdict Verdict, ulong NextEpoch)> ObserveAsync(string role, LeaseReply reply, ScopeRoster roster, CancellationToken ct)
    {
        RoleMemory memory;
        lock (gate)
        {
            memory = Memory(roster.Scope, role);
        }

        await memory.Gate.WaitAsync(ct);
        try
        {
            LeaseVerdict verdict;
            ulong floor;
            lock (gate)
            {
                var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
                memory.Observe(reply.Lease, roster, now);
                verdict = memory.Judge(roster, now);
                floor = memory.Floor;
            }

            if (memory.Unsaved)
            {
                await StoreAsync(roster.Scope + "." + role, memory, ct);
            }

            return (verdict, Math.Min(Math.Max(floor, reply.Epoch) + 1, reply.Epoch + MaxCatchUp));
        }
        finally
        {
            memory.Gate.Release();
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

    private RoleMemory Memory(string scope, string role)
    {
        if (!roles.TryGetValue((scope, role), out var memory))
        {
            roles[(scope, role)] = memory = new RoleMemory();
        }

        return memory;
    }

    // The value is a RosterChunk: the leases as signed, and the floor as its revision. Called under the memory's gate,
    // which alone changes it.
    private async Task StoreAsync(string key, RoleMemory memory, CancellationToken ct)
    {
        var value = new RosterChunk { Revision = memory.Floor };
        value.Records.AddRange(memory.Highest.Select(l => l.Record));
        try
        {
            await bucket.PutAsync(key, value.ToByteArray(), ct);
            memory.Unsaved = false;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warn("lease " + key + " not stored, a restart now would forget it: " + e.Message);
        }
    }
}
