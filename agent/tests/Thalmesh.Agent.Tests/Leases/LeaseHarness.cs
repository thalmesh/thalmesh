using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.Local.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Leases;

/// <summary>Node-a's lease code on a real roster: node-a and node-b may hold "dispatcher", node-c may not.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
internal sealed class LeaseHarness : IDisposable
{
    public const string Role = "dispatcher";
    private readonly FlakyBucket bucket = new();

    private readonly Dictionary<string, RoleHolder> holders = [];

    public LeaseHarness()
    {
        Real = new RealScope(
            new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b", ["node-c"] = "mbx0000000000c" },
            Now,
            new Dictionary<string, string[]> { ["node-a"] = [Role], ["node-b"] = [Role] });
        Rosters = Real.RostersOf("node-a", Clock);
        Hub = new FakeHubLeases(() => Rosters.Verified(RealScope.Scope)!, Clock);
        Restart();
    }

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));

    public FakeHubLeases Hub { get; }

    public FlakyBucket Bucket => bucket;

    /// <summary>What the lease code warned of.</summary>
    public List<string> Warnings { get; } = [];

    public RealScope Real { get; }

    public IdentityRosters Rosters { get; }

    public LeaseBook Book { get; private set; } = null!;

    public ScopeLeases Leases { get; private set; } = null!;

    public long Now => Clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>The node that holds the role by what the agent knows, without asking a hub.</summary>
    public string? Known => Book.HolderOf(Rosters.Verified(RealScope.Scope)!, Role);

    /// <summary>Starts node-a's lease code again on the same bucket.</summary>
    public void Restart()
    {
        holders.Clear();
        Book = new LeaseBook(bucket, Clock, Warnings.Add);
        Leases = new ScopeLeases(RealScope.Scope, Hub, Book, Rosters);
    }

    public Task LoadAsync() => Book.LoadAsync(Rosters.Verified(RealScope.Scope)!, CancellationToken.None);

    public Task<RoleHoldResult> HoldAsync(ulong epoch, string role = Role) => Holder(role).HoldAsync(epoch, CancellationToken.None);

    public RoleHolder Holder(string role = Role)
    {
        if (!holders.TryGetValue(role, out var holder))
        {
            var keys = ScopeKeys.Load(Real.StateDir("node-a"), RealScope.Scope);
            holders[role] = holder = new RoleHolder(Leases, keys, RealScope.Scope, "node-a", role, Clock);
        }

        return holder;
    }

    public Task<RoleLease> GetAsync(string role = Role, string scope = RealScope.Scope) =>
        new LeaseGetService(new Dictionary<string, ScopeLeases> { [RealScope.Scope] = Leases })
            .GetAsync(new RoleLeaseQuery { Scope = scope, Role = role }.ToByteArray(), CancellationToken.None);

    /// <summary>The hub now stores a lease of node, renewed the given time ago.</summary>
    public void Store(string node, ulong epoch, TimeSpan ago = default) => Hub.Set(Role, Lease(node, epoch, ago), ago);

    public SignedRecord Lease(string node, ulong epoch, TimeSpan ago = default) => LeaseAt(node, epoch, Now - (long)ago.TotalMilliseconds);

    public SignedRecord LeaseAt(string node, ulong epoch, long renewedAt) => RosterRecords.Sign(
        Real.IdentityKey(node),
        RecordType.Lease,
        new LeaseRecord { Scope = RealScope.Scope, Role = Role, HolderNode = node, Epoch = epoch, RenewedAtUnixMs = renewedAt });

    /// <summary>Revokes node in node-a's roster.</summary>
    public void Revoke(string node)
    {
        Real.Revoke(node, "node-a");
        Rosters.ReloadAll();
    }

    /// <summary>Takes every record that names node out of node-a's copy, as after the root revoked its admin.</summary>
    public void Forget(string node)
    {
        var rest = Real.Records.Where(r => !(r.Type == RecordType.Node && NodeRecord.Parser.ParseFrom(r.Record).NodeId == node));
        new FileRosterSource(Real.StateDir("node-a")).Write(RealScope.Scope, [.. rest]);
        Rosters.ReloadAll();
    }

    /// <summary>Enrols node-b again with a new key and the same role.</summary>
    public void ReEnrolNodeB()
    {
        Real.Revoke("node-b", "node-a");
        var again = Real.ClaimWithKey("node-b", "mbx0000000000b", Now, out _, Role);
        new FileRosterSource(Real.StateDir("node-a")).Write(RealScope.Scope, [.. Real.Records, again]);
        Rosters.ReloadAll();
        Assert.True(Rosters.Verified(RealScope.Scope)!.TryGetNode("node-b", out _));
    }

    public void Dispose() => Real.Dispose();
}
