using Google.Protobuf;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Leases;

/// <summary>
/// A hub's lease store with the hub's rules for roles other than hub (hub/src/Thalmesh.Hub.Core/Records/LeaseStore.cs,
/// which this solution cannot reference; keep them in step), its own clock and ways to fail.
/// </summary>
internal sealed class FakeHubLeases(Func<ScopeRoster> roster, TimeProvider clock) : IHubLeases
{
    private const ulong MaxCatchUp = 1024;
    private readonly Dictionary<string, (SignedRecord Record, DateTimeOffset StoredAt)> stored = [];

    /// <summary>How far this hub's clock is ahead.</summary>
    public TimeSpan Ahead { get; set; }

    /// <summary>No hub answers.</summary>
    public bool Down { get; set; }

    /// <summary>The put is stored, but its reply and every later answer are lost.</summary>
    public bool GoesDownAfterPut { get; set; }

    /// <summary>The put is stored, but its reply is lost.</summary>
    public bool LosePutReply { get; set; }

    /// <summary>Puts are accepted by another hub than the one that answers a get.</summary>
    public bool StoresElsewhere { get; set; }

    public int Puts { get; private set; }

    private DateTimeOffset Now => clock.GetUtcNow() + Ahead;

    /// <summary>Puts a lease in the store without any rule.</summary>
    public void Set(string role, SignedRecord record, TimeSpan ago = default) => stored[role] = (record, Now - ago);

    public void Clear() => stored.Clear();

    public Task<byte[]?> GetAsync(string role, CancellationToken ct) =>
        Task.FromResult(Down ? null : stored.TryGetValue(role, out var s) ? s.Record.ToByteArray() : (byte[]?)[]);

    public Task<PutResult?> PutAsync(SignedRecord lease, CancellationToken ct)
    {
        Puts++;
        if (Down)
        {
            return Task.FromResult<PutResult?>(null);
        }

        var refusal = StoresElsewhere ? null : Check(lease);
        if (refusal is null && !StoresElsewhere)
        {
            stored[LeaseRecord.Parser.ParseFrom(lease.Record).Role] = (lease, Now);
        }

        Down = GoesDownAfterPut;
        return Task.FromResult(GoesDownAfterPut || LosePutReply ? null : new PutResult { Ok = refusal is null, Reason = refusal ?? string.Empty });
    }

    private string? Check(SignedRecord signed)
    {
        if (!roster().TryVerifyLease(signed, out var l))
        {
            return "does not verify";
        }

        if (l.RenewedAtUnixMs > (Now + TimeSpan.FromMinutes(2)).ToUnixTimeMilliseconds())
        {
            return "renewed_at is in the future";
        }

        if (l.RenewedAtUnixMs < (Now - TimeSpan.FromMinutes(2)).ToUnixTimeMilliseconds())
        {
            return "renewed_at is behind this hub's clock";
        }

        if (!stored.TryGetValue(l.Role, out var s))
        {
            return l.Epoch <= MaxCatchUp ? null : "first lease too high";
        }

        var cur = LeaseRecord.Parser.ParseFrom(s.Record.Record);
        var gone = !roster().TryVerifyLease(s.Record, out _);
        var end = Now - TimeSpan.FromMinutes(10);
        var expired = gone || s.StoredAt <= end || cur.RenewedAtUnixMs <= (end - TimeSpan.FromMinutes(2)).ToUnixTimeMilliseconds();
        if (l.Epoch > cur.Epoch + MaxCatchUp)
        {
            return "too far past the stored epoch";
        }

        if (l.Epoch > cur.Epoch && l.HolderNode == cur.HolderNode && !gone)
        {
            return null;
        }

        if (l.Epoch > cur.Epoch + 1)
        {
            return expired ? null : "a jump waits";
        }

        if (l.Epoch == cur.Epoch && l.HolderNode == cur.HolderNode)
        {
            return l.RenewedAtUnixMs > cur.RenewedAtUnixMs ? null : "a renewal needs a later renewed_at";
        }

        return l.Epoch != cur.Epoch + 1 ? $"a takeover takes epoch {cur.Epoch + 1}" : expired ? null : "held by " + cur.HolderNode;
    }
}
