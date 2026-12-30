using System.Globalization;
using Google.Protobuf;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The LEASE bucket in the hub-only account: role.&lt;role&gt; holds the current signed LeaseRecord. A lease is
/// accepted when the holder is a valid node allowed the role and signed it. The same holder renews at the same epoch
/// with a later renewed_at, at most 2 minutes ahead (a replayed record is refused, and the same record again changes
/// nothing, whatever its signature bytes); another holder takes over with exactly epoch + 1 after 10 minutes without
/// renewal, at once when the stored holder is no longer a valid node allowed the role, or at once when the taker comes
/// earlier in the ScopeRecord's hub order than the stored holder (fail-back). A store that is empty, or whose lease
/// has expired, accepts a valid lease with a higher epoch, at most 1024 past what it holds (empty: 0), then applies
/// these rules to it; a jump never displaces a live holder, but the holder itself may raise its own epoch (after a
/// healed partition). Fail-back ranks on the ScopeRecord's hubs that are valid nodes allowed the role (contract 3.3). How old a
/// lease is: <see cref="LeaseAge"/>.
/// </summary>
public sealed class LeaseStore
{
    /// <summary>How long a lease stands without renewal before another holder may take it.</summary>
    public static readonly TimeSpan Takeover = TimeSpan.FromMinutes(10);

    /// <summary>The most epochs a catch-up may go past what this store holds (an empty store holds 0).</summary>
    public const ulong MaxCatchUp = 1024;

    /// <summary>
    /// The most epochs a lease read from another hub may go past what this store holds when that is nothing, or a lease
    /// that is over or void, and only for a lease renewed within the last 2 minutes: it is alive here afterwards, so
    /// the next such step waits for the takeover time. A hub that was away must be able to follow; a hostile hub must
    /// not reach the maximum.
    /// </summary>
    public const ulong MaxFollow = 1_000_000;

    /// <summary>The highest lease epoch accepted: 19 years of steps of <see cref="MaxFollow"/>, one per takeover time.</summary>
    public const ulong MaxEpoch = 1_000_000_000_000;

    private readonly INatsKVStore kv;
    private readonly TimeProvider clock;
    private readonly LeaseAge age;

    /// <summary>Creates a store on the LEASE bucket.</summary>
    public LeaseStore(INatsKVStore kv, TimeProvider clock)
    {
        this.kv = kv;
        this.clock = clock;
        age = new LeaseAge(clock);
    }

    /// <summary>The current lease of a role and when the hub stored it, or null.</summary>
    public async Task<(SignedRecord Record, DateTimeOffset StoredAt)?> GetAsync(string role, CancellationToken ct = default)
    {
        try
        {
            var e = await kv.GetEntryAsync<byte[]>("role." + role, cancellationToken: ct);
            return e.Value is { Length: > 0 } v ? (SignedRecord.Parser.ParseFrom(v), e.Created) : null;
        }
        catch (NatsKVKeyDeletedException)
        {
            return null;
        }
        catch (NatsKVKeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Checks and stores a lease; returns the refusal reason, or null when stored.</summary>
    public async Task<string?> PutAsync(string scope, SignedRecord s, RosterState roster, IRecordVerifier v, CancellationToken ct = default)
    {
        var (l, invalid) = Check(scope, s, roster, v);
        if (l is null)
        {
            return invalid;
        }

        var stored = await GetAsync(l.Role, ct);
        if (stored is not null && RecordOrder.Identity(stored.Value.Record) == RecordOrder.Identity(s))
        {
            return null; // the same record again (e.g. sent to every hub): nothing changes, the renewal time stays
        }

        // An empty store (a new hub, a recreated bucket) takes any valid lease: fencing needs the epoch to rise.
        var refusal = stored is null
            ? (l.Epoch <= MaxCatchUp ? null : $"a first lease here goes at most to epoch {MaxCatchUp}")
            : CheckAgainstStored(l, stored.Value, roster);
        if (refusal is not null)
        {
            return refusal;
        }

        await kv.PutAsync("role." + l.Role, s.ToByteArray(), cancellationToken: ct);
        return null;
    }

    /// <summary>
    /// What this hub can say about a put without its store: the decoded lease, or null with the reason it is refused.
    /// </summary>
    public (LeaseRecord? Lease, string Refusal) Check(string scope, SignedRecord s, RosterState roster, IRecordVerifier v)
    {
        var (l, invalid) = LeaseRules.Verify(s, roster, scope, v);
        if (l is null)
        {
            return (null, invalid);
        }

        if (l.Epoch == 0 || l.Epoch > MaxEpoch)
        {
            return (null, $"epoch must be 1 to {MaxEpoch}");
        }

        // Both times are named: whoever reads the refusal has to find out whose clock is wrong.
        var now = clock.GetUtcNow();
        if (!HasPlausibleTime(l))
        {
            return (null, $"renewed_at {Time(l.RenewedAtUnixMs)} is missing or in the future, by this hub's clock {Time(now.ToUnixTimeMilliseconds())}");
        }

        // Such a lease would be over soon after it is stored, and its holder would not know why.
        return l.Role != HubLeaseLoop.Role && l.RenewedAtUnixMs < (now - RecordVerifier.Skew).ToUnixTimeMilliseconds()
            ? (null, $"renewed_at {Time(l.RenewedAtUnixMs)} is more than 2 minutes behind this hub's clock {Time(now.ToUnixTimeMilliseconds())}")
            : (l, string.Empty);
    }

    /// <summary>
    /// Keeps a lease read from another hub when it is to replace the stored one (contract 3.3): it verifies now, and
    /// the stored one is missing, void, over while the other is not, or loses by <see cref="LeaseOrder"/>. The epoch
    /// rises by at most <see cref="MaxCatchUp"/> over a living lease, else by <see cref="MaxFollow"/>. Returns whether
    /// it was stored. Never for the hub role, whose holder puts its lease on every hub itself.
    /// </summary>
    public async Task<bool> MergeAsync(string scope, SignedRecord s, RosterState roster, IRecordVerifier v, CancellationToken ct = default)
    {
        var (l, _) = LeaseRules.Verify(s, roster, scope, v);
        if (l is null || l.Role == HubLeaseLoop.Role || l.Epoch == 0 || l.Epoch > MaxEpoch || !HasPlausibleTime(l))
        {
            return false;
        }

        var held = 0ul;
        var room = l.RenewedAtUnixMs >= (clock.GetUtcNow() - RecordVerifier.Skew).ToUnixTimeMilliseconds() ? MaxFollow : MaxCatchUp;
        if (await GetAsync(l.Role, ct) is { } stored)
        {
            var cur = LeaseRecord.Parser.ParseFrom(stored.Record.Record);
            held = cur.Epoch;
            if (Stands(stored.Record, cur, roster))
            {
                var sinceStored = age.Of(stored.Record, cur, stored.StoredAt);
                if (!Replaces(l, cur, sinceStored))
                {
                    return false;
                }

                room = sinceStored < Takeover ? MaxCatchUp : room;
            }
        }

        if (l.Epoch > held + room)
        {
            return false;
        }

        await kv.PutAsync("role." + l.Role, s.ToByteArray(), cancellationToken: ct);
        return true;
    }

    // A holder that is gone must not displace one that is alive, whatever its epoch. A stored lease renewed in the
    // future (by a clock that was ahead) says nothing about its age, so there the time it is stored counts.
    private bool Replaces(LeaseRecord candidate, LeaseRecord current, TimeSpan sinceStored)
    {
        var now = clock.GetUtcNow();
        var over = HasPlausibleTime(current) ? LeaseAge.IsOver(current, now) : sinceStored >= Takeover;
        return LeaseAge.IsOver(candidate, now) == over ? LeaseOrder.Replaces(candidate, current) : over;
    }

    private static string Time(long ms) => ms is > 0 and < 253_402_300_800_000 // the year 10000
        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
        : ms.ToString(CultureInfo.InvariantCulture);

    // Compared as numbers: renewed_at comes from another node and need not be a time at all.
    private bool HasPlausibleTime(LeaseRecord l) =>
        l.RenewedAtUnixMs > 0 && l.RenewedAtUnixMs <= (clock.GetUtcNow() + RecordVerifier.Skew).ToUnixTimeMilliseconds();

    // False for a void lease: its holder is no longer a valid node allowed the role, or was enrolled again since (the
    // stored lease is signed by an old key).
    private static bool Stands(SignedRecord record, LeaseRecord l, RosterState roster) =>
        roster.ValidNode(l.HolderNode) is { } holder && holder.RolesAllowed.Contains(l.Role) && record.Signature?.KeyId == holder.KeyId;

    private string? CheckAgainstStored(LeaseRecord l, (SignedRecord Record, DateTimeOffset StoredAt) stored, RosterState roster)
    {
        var cur = LeaseRecord.Parser.ParseFrom(stored.Record.Record);
        var holderGone = !Stands(stored.Record, cur, roster);
        var expired = holderGone || age.Of(stored.Record, cur, stored.StoredAt) >= Takeover;
        if (l.Epoch > cur.Epoch + MaxCatchUp)
        {
            return $"at most {MaxCatchUp} epochs past the stored epoch {cur.Epoch}"; // no holder can pin the epoch near its maximum
        }

        if (l.Epoch > cur.Epoch && l.HolderNode == cur.HolderNode && !holderGone)
        {
            return null; // the holder raises its own epoch (it fenced itself after reading a higher epoch elsewhere)
        }

        if (l.Epoch > cur.Epoch + 1)
        {
            // Catch-up only over an expired (or void) lease: a store cannot tell 'behind' from 'skipped', so a jump
            // never displaces a live holder.
            return expired ? null : $"held by {cur.HolderNode}; a jump past epoch {cur.Epoch + 1} waits until that lease expires";
        }

        if (l.Epoch == cur.Epoch && l.HolderNode == cur.HolderNode)
        {
            // A renewal keeps the epoch and must be newer than the stored one, so a replayed old record cannot keep
            // a dead holder's lease alive.
            return l.RenewedAtUnixMs > cur.RenewedAtUnixMs ? null : "a renewal needs a later renewed_at";
        }

        if (l.Epoch != cur.Epoch + 1)
        {
            return $"a takeover takes epoch {cur.Epoch + 1}";
        }

        if (expired || MorePreferred(roster, l.Role, l.HolderNode, cur.HolderNode))
        {
            return null; // takeover of an expired or void lease, or fail-back by the more preferred hub
        }

        return $"held by {cur.HolderNode}, renewed within the last 10 minutes";
    }

    // Ranked on the same list as the decider: the ScopeRecord's hubs that are valid nodes allowed the role.
    private static bool MorePreferred(RosterState roster, string role, string taker, string holder)
    {
        var hubs = roster.Scope?.Hubs.Where(h => roster.ValidNode(h)?.RolesAllowed.Contains(role) == true).ToList() ?? [];
        var t = hubs.IndexOf(taker);
        var h = hubs.IndexOf(holder);
        return t >= 0 && (h < 0 || t < h);
    }
}
