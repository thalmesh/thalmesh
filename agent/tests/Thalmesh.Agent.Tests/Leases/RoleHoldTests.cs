using Google.Protobuf;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Messaging.Local.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Leases;

/// <summary>Taking and renewing a role (RoleHold and RoleHoldResult in local.proto).</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RoleHoldTests : IDisposable
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private readonly LeaseHarness h = new();

    public void Dispose() => h.Dispose();

    [Fact]
    public async Task TheFirstTake_HoldsEpochOne()
    {
        var held = await h.HoldAsync(0);
        Assert.Equal((RoleHoldOutcome.Held, 1UL, h.Now), (held.Outcome, held.Epoch, held.RenewedAtUnixMs));
        Assert.Equal("node-a", h.Known);
    }

    [Fact]
    public async Task ARenewal_KeepsTheEpoch()
    {
        await h.HoldAsync(0);
        h.Clock.Advance(Minute);
        var held = await h.HoldAsync(1);
        Assert.Equal((RoleHoldOutcome.Held, 1UL, h.Now), (held.Outcome, held.Epoch, held.RenewedAtUnixMs));
    }

    [Fact]
    public async Task ASecondTake_EndsTheFirstOnesLease()
    {
        await h.HoldAsync(0);
        Assert.Equal(2UL, (await h.HoldAsync(0)).Epoch);
        Assert.Equal(RoleHoldOutcome.NotHeld, (await h.HoldAsync(1)).Outcome);
        Assert.Equal(RoleHoldOutcome.Held, (await h.HoldAsync(2)).Outcome);
    }

    [Fact]
    public async Task ALeaseTenMinutesOld_IsNotRenewed_AndATakeRaisesTheEpoch()
    {
        await h.HoldAsync(0);
        h.Clock.Advance(10 * Minute);
        Assert.Equal((RoleHoldOutcome.NotHeld, 1), ((await h.HoldAsync(1)).Outcome, h.Hub.Puts));
        Assert.Equal(2UL, (await h.HoldAsync(0)).Epoch);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task ARoleAnotherNodeHolds_IsNotHeld(ulong epoch)
    {
        h.Store("node-b", 3);
        Assert.Equal((RoleHoldOutcome.NotHeld, 0), ((await h.HoldAsync(epoch)).Outcome, h.Hub.Puts));
    }

    [Fact]
    public async Task AnotherNodesExpiredLease_IsTakenOverWithTheNextEpoch()
    {
        h.Store("node-b", 3, 10 * Minute);
        Assert.Equal((RoleHoldOutcome.Held, 4UL), ((await h.HoldAsync(0)).Outcome, h.Hub.Stored.Count == 1 ? (await h.GetAsync()).Epoch : 0));
    }

    [Fact]
    public async Task ARevokedHoldersLease_IsTakenOverAtOnceWithTheNextEpoch()
    {
        h.Store("node-b", 3);
        h.Revoke("node-b");
        var held = await h.HoldAsync(0);
        Assert.Equal((RoleHoldOutcome.Held, 4UL), (held.Outcome, held.Epoch));
    }

    [Fact]
    public async Task AVoidLeaseThatNoStoredNodeSigned_DoesNotRaiseTheEpoch()
    {
        var forged = h.Lease("node-c", 900);
        forged.Signature.Value = ByteString.CopyFrom(new byte[64]);
        h.Hub.Stored[LeaseHarness.Role] = forged;
        Assert.Equal(1UL, (await h.HoldAsync(0)).Epoch);
    }

    [Fact]
    public async Task ATake_GoesNoFurtherPastTheHubsEpochThanAHubAccepts()
    {
        h.Store("node-b", 5000);
        await h.GetAsync();
        h.Clock.Advance(10 * Minute);
        h.Hub.Stored.Clear();
        Assert.Equal(1024UL, (await h.HoldAsync(0)).Epoch);
    }

    [Theory]
    [InlineData("hub")]
    [InlineData("assistant")]
    public async Task ARoleTheRecordDoesNotAllow_AndTheHubsRole_AreNotAllowed(string role)
    {
        h.Hub.Down = true;
        Assert.Equal(RoleHoldOutcome.NotAllowed, (await h.HoldAsync(0, role)).Outcome);
    }

    [Fact]
    public async Task ARevokedNode_IsNotAllowed()
    {
        await h.HoldAsync(0);
        h.Revoke("node-a");
        Assert.Equal(RoleHoldOutcome.NotAllowed, (await h.HoldAsync(1)).Outcome);
    }

    [Fact]
    public async Task WithoutAHub_ThereIsNoAnswer_AndTheLeaseIsRenewableAfterwards()
    {
        await h.HoldAsync(0);
        h.Hub.Down = true;
        h.Clock.Advance(5 * Minute);
        Assert.Equal(RoleHoldOutcome.NoAnswer, (await h.HoldAsync(1)).Outcome);
        h.Hub.Down = false;
        Assert.Equal(RoleHoldOutcome.Held, (await h.HoldAsync(1)).Outcome);
    }

    [Fact]
    public async Task ALeaseThatCannotBeReadBack_IsNoAnswer_AndTheNextTakeGoesAboveIt()
    {
        h.Hub.GoesDownAfterPut = true;
        Assert.Equal(RoleHoldOutcome.NoAnswer, (await h.HoldAsync(0)).Outcome);
        h.Hub.GoesDownAfterPut = h.Hub.Down = false;
        Assert.Equal(2UL, (await h.HoldAsync(0)).Epoch);
    }

    [Fact]
    public async Task AStoredLeaseWhosePutReplyWasLost_IsHeld()
    {
        h.Hub.LosePutReply = true;
        Assert.Equal(RoleHoldOutcome.Held, (await h.HoldAsync(0)).Outcome);
    }

    [Fact]
    public async Task ARefusedPut_IsNoAnswer()
    {
        await h.HoldAsync(0);
        h.Hub.Refuse = "not now";
        h.Clock.Advance(Minute);
        var renewal = await h.HoldAsync(1);
        Assert.Equal((RoleHoldOutcome.NoAnswer, "refused by the hub: not now"), (renewal.Outcome, renewal.Reason));
        Assert.Equal(RoleHoldOutcome.NoAnswer, (await h.HoldAsync(0)).Outcome);
    }

    [Fact]
    public async Task AContestedEpoch_IsNotHeld()
    {
        await h.HoldAsync(0);
        h.Store("node-b", 1);
        Assert.Equal(RoleHoldOutcome.NotHeld, (await h.HoldAsync(1)).Outcome);
        Assert.Equal(RoleHoldOutcome.NotHeld, (await h.HoldAsync(0)).Outcome);
    }

    [Fact]
    public async Task ARestartedAgent_RenewsTheLeaseItSignedBefore_ButNotAnOlderEpoch()
    {
        await h.HoldAsync(0);
        await h.HoldAsync(0);
        h.Store("node-a", 1);
        h.Restart();
        h.Clock.Advance(Minute);
        await h.LoadAsync();
        Assert.Equal(RoleHoldOutcome.NotHeld, (await h.HoldAsync(1)).Outcome);
        Assert.Equal(RoleHoldOutcome.Held, (await h.HoldAsync(2)).Outcome);
    }

    [Theory]
    [InlineData("local.v1.ctl.role.hold.scope-b.dispatcher", RoleHoldOutcome.NotAllowed)]
    [InlineData("local.v1.ctl.role.hold.scope-a.dispatcher", RoleHoldOutcome.Held)]
    public async Task TheService_TakesScopeAndRoleFromTheSubject(string subject, RoleHoldOutcome outcome)
    {
        var service = new RoleHoldService(new Dictionary<string, RoleHolder> { [RealScope.Scope] = h.Holder }, _ => Task.CompletedTask);
        Assert.Equal(outcome, (await service.HoldAsync(subject, new RoleHold().ToByteArray(), CancellationToken.None)).Outcome);
        Assert.Equal(RoleHoldOutcome.NoAnswer, (await service.HoldAsync(subject, [0xff], CancellationToken.None)).Outcome);
    }
}
