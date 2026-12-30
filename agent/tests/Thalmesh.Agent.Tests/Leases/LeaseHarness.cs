using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Storage;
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
    private readonly MemoryKvBucket bucket = new("LEASES");

    public LeaseHarness()
    {
        Real = new RealScope(
            new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b", ["node-c"] = "mbx0000000000c" },
            Now,
            new Dictionary<string, string[]> { ["node-a"] = [Role], ["node-b"] = [Role] });
        Rosters = Real.RostersOf("node-a", Clock);
        Restart();
    }

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));

    public FakeHubLeases Hub { get; } = new();

    public RealScope Real { get; }

    public IdentityRosters Rosters { get; }

    public LeaseBook Book { get; private set; } = null!;

    public ScopeLeases Leases { get; private set; } = null!;

    public RoleHolder Holder { get; private set; } = null!;

    public long Now => Clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>The node that holds the role by what the agent knows, without asking a hub.</summary>
    public string? Known => Book.HolderOf(Rosters.Verified(RealScope.Scope)!, Role);

    /// <summary>Starts node-a's lease code again on the same bucket.</summary>
    public void Restart()
    {
        var source = new FileRosterSource(Real.StateDir("node-a"));
        var keys = ScopeKeys.Load(Real.StateDir("node-a"), RealScope.Scope);
        Book = new LeaseBook(bucket, Clock, w => Assert.Fail(w));
        Leases = new ScopeLeases(RealScope.Scope, Hub, Book, Rosters, source);
        Holder = new RoleHolder(Leases, new LeaseSigner(keys.Signer, RealScope.Scope, "node-a", () => Now), keys, RealScope.Scope, "node-a");
    }

    public Task LoadAsync() => Book.LoadAsync(Rosters.Verified(RealScope.Scope)!, CancellationToken.None);

    public Task<RoleHoldResult> HoldAsync(ulong epoch, string role = Role) => Holder.HoldAsync(role, epoch, CancellationToken.None);

    public Task<RoleLease> GetAsync(string role = Role, string scope = RealScope.Scope) =>
        new LeaseGetService(new Dictionary<string, ScopeLeases> { [RealScope.Scope] = Leases })
            .GetAsync(new RoleLeaseQuery { Scope = scope, Role = role }.ToByteArray(), CancellationToken.None);

    /// <summary>The hub now stores a lease of node, renewed the given time ago.</summary>
    public void Store(string node, ulong epoch, TimeSpan ago = default) => Hub.Stored[Role] = Lease(node, epoch, ago);

    public SignedRecord Lease(string node, ulong epoch, TimeSpan ago = default) => RosterRecords.Sign(
        Real.IdentityKey(node),
        RecordType.Lease,
        new LeaseRecord { Scope = RealScope.Scope, Role = Role, HolderNode = node, Epoch = epoch, RenewedAtUnixMs = Now - (long)ago.TotalMilliseconds });

    /// <summary>Revokes node in node-a's roster.</summary>
    public void Revoke(string node)
    {
        Real.Revoke(node, "node-a");
        Rosters.ReloadAll();
    }

    public void Dispose() => Real.Dispose();
}
