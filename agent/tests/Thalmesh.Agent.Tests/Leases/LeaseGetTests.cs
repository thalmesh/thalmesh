using Google.Protobuf;
using Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Leases;

/// <summary>Who holds a role, as lease.get answers it (RoleLease in local.proto).</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LeaseGetTests : IDisposable
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private readonly LeaseHarness h = new();

    public void Dispose() => h.Dispose();

    [Fact]
    public async Task AFreshLease_IsHeld()
    {
        h.Store("node-b", 3, Minute);
        var lease = await h.GetAsync();
        Assert.Equal((RoleLeaseState.Held, "node-b", 3UL, h.Now - 60_000), (lease.State, lease.HolderNode, lease.Epoch, lease.RenewedAtUnixMs));
        Assert.Equal("node-b", h.Known);
    }

    [Fact]
    public async Task ALease_ExpiresExactlyTenMinutesAfterItsRenewal()
    {
        h.Store("node-b", 3);
        await h.GetAsync();
        h.Clock.Advance((10 * Minute) - TimeSpan.FromMilliseconds(1));
        Assert.Equal((RoleLeaseState.Held, "node-b"), ((await h.GetAsync()).State, h.Known));
        h.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var lease = await h.GetAsync();
        Assert.Equal((RoleLeaseState.Expired, "node-b", 3UL, null), (lease.State, lease.HolderNode, lease.Epoch, h.Known));
    }

    [Fact]
    public async Task NoLease_IsNone_AndNoHub_IsUnknown()
    {
        Assert.Equal(RoleLeaseState.None, (await h.GetAsync()).State);
        h.Hub.Down = true;
        Assert.Equal(RoleLeaseState.Unknown, (await h.GetAsync()).State);
    }

    [Fact]
    public async Task WithoutAHub_TheRequestIsUnknown_ButMailStillGoesToTheLastHolder()
    {
        h.Store("node-b", 3);
        await h.GetAsync();
        h.Hub.Down = true;
        Assert.Equal((RoleLeaseState.Unknown, "node-b"), ((await h.GetAsync()).State, h.Known));
    }

    [Theory]
    [InlineData("nobody-may", "scope-a")]
    [InlineData("dispatcher", "scope-b")]
    public async Task ARoleOrScopeNotKnownHere_IsUnknown(string role, string scope) =>
        Assert.Equal(RoleLeaseState.Unknown, (await h.GetAsync(role, scope)).State);

    [Fact]
    public async Task AHubThatIsBehind_DoesNotBringBackTheOlderHolder()
    {
        h.Store("node-b", 4);
        await h.GetAsync();
        h.Store("node-a", 3);
        Assert.Equal(("node-b", 4UL), ((await h.GetAsync()).HolderNode, (await h.GetAsync()).Epoch));
        h.Hub.Clear();
        Assert.Equal("node-b", (await h.GetAsync()).HolderNode);
    }

    [Fact]
    public async Task TheHighestLeaseSeen_IsKeptOverARestart()
    {
        h.Store("node-b", 4);
        await h.GetAsync();
        h.Restart();
        Assert.Null(h.Known);
        await h.LoadAsync();
        Assert.Equal("node-b", h.Known);
        h.Store("node-a", 3);
        Assert.Equal("node-b", (await h.GetAsync()).HolderNode);
    }

    [Fact]
    public async Task OnceTheHighestIsStale_TheHubsLowerLeaseCounts()
    {
        h.Store("node-b", 4);
        await h.GetAsync();
        h.Clock.Advance(10 * Minute);
        h.Store("node-a", 3);
        var lease = await h.GetAsync();
        Assert.Equal((RoleLeaseState.Held, "node-a", 3UL), (lease.State, lease.HolderNode, lease.Epoch));
    }

    [Fact]
    public async Task TwoHoldersAtTheHighestEpoch_AreContested()
    {
        h.Store("node-b", 4);
        await h.GetAsync();
        h.Store("node-a", 4);
        var lease = await h.GetAsync();
        Assert.Equal((RoleLeaseState.Contested, string.Empty, 4UL, 0L, null), (lease.State, lease.HolderNode, lease.Epoch, lease.RenewedAtUnixMs, h.Known));
    }

    [Fact]
    public async Task ARevokedHoldersLease_IsVoidAtOnce()
    {
        h.Store("node-b", 4);
        await h.GetAsync();
        h.Revoke("node-b");
        Assert.Null(h.Known);
        Assert.Equal(RoleLeaseState.None, (await h.GetAsync()).State);
    }

    [Fact]
    public async Task ALeaseTheHolderMayNotHave_IsNone()
    {
        h.Store("node-c", 4);
        Assert.Equal(RoleLeaseState.None, (await h.GetAsync()).State);
    }

    [Fact]
    public async Task ALeaseFromTheFuture_IsNotHeld()
    {
        h.Store("node-b", 4, -2 * Minute);
        Assert.Equal(RoleLeaseState.Held, (await h.GetAsync()).State);
        h.Store("node-b", 5, -3 * Minute);
        Assert.Equal((RoleLeaseState.Unknown, null), ((await h.GetAsync()).State, h.Known));
    }

    [Fact]
    public async Task ALeaseFromTheFuture_IsNotRemembered()
    {
        h.Store("node-b", 5, TimeSpan.FromDays(-365));
        await h.GetAsync();
        h.Restart();
        await h.LoadAsync();
        h.Store("node-a", 3);
        Assert.Equal("node-a", (await h.GetAsync()).HolderNode);
    }

    [Theory]
    [InlineData(long.MaxValue, RoleLeaseState.Unknown)]
    [InlineData(long.MinValue, RoleLeaseState.Expired)]
    public async Task AnyRenewalTime_IsJudgedWithoutAnError(long renewedAt, RoleLeaseState state)
    {
        h.Hub.Set(LeaseHarness.Role, h.LeaseAt("node-b", 5, renewedAt));
        Assert.Equal((state, null), ((await h.GetAsync()).State, h.Known));
        Assert.Equal((state, null), ((await h.GetAsync()).State, h.Known));
    }

    [Fact]
    public async Task ALeaseSignedWithTheHoldersOldKey_IsVoid()
    {
        h.Store("node-b", 4);
        await h.GetAsync();
        h.ReEnrolNodeB();
        Assert.Null(h.Known);
        Assert.Equal(RoleLeaseState.None, (await h.GetAsync()).State);
    }

    [Fact]
    public async Task AFailedWrite_IsReportedAndMadeAgain()
    {
        h.Bucket.FailPuts = 1;
        h.Store("node-b", 4);
        await h.GetAsync();
        Assert.Single(h.Warnings);
        await h.GetAsync();
        h.Restart();
        await h.LoadAsync();
        Assert.Equal("node-b", h.Known);
    }

    [Fact]
    public async Task TheRefresh_LooksUpEveryRole()
    {
        h.Store("node-b", 4);
        await h.Leases.RefreshAsync(CancellationToken.None);
        Assert.Equal("node-b", h.Known);
        Assert.Equal(["dispatcher", "hub"], h.Leases.Roles());
    }

    [Fact]
    public async Task ARecordThatIsNotThisRolesLease_IsNone()
    {
        h.Hub.Set(LeaseHarness.Role, h.Real.Records[0]);
        Assert.Equal(RoleLeaseState.None, (await h.GetAsync()).State);
        var other = h.Lease("node-b", 2).Clone();
        other.Signature.Value = ByteString.CopyFrom(new byte[64]);
        h.Hub.Set(LeaseHarness.Role, other);
        Assert.Equal(RoleLeaseState.None, (await h.GetAsync()).State);
    }
}
