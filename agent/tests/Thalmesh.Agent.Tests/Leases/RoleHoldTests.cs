using Google.Protobuf;
using Thalmesh.Agent.Crypto.Leases;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Messaging.Local.V1;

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
        Assert.Equal((RoleHoldOutcome.Held, 4UL), ((await h.HoldAsync(0)).Outcome, (await h.GetAsync()).Epoch));
    }

    [Fact]
    public async Task ARevokedHoldersLease_IsTakenOverAtOnceWithTheNextEpoch()
    {
        h.Store("node-b", 3);
        h.Revoke("node-b");
        var held = await h.HoldAsync(0);
        Assert.Equal((RoleHoldOutcome.Held, 4UL), (held.Outcome, held.Epoch));
    }

    // The root revoked the admin that enrolled the holder: the agent has no record of the holder any more, but the hub
    // still compares with the epoch it stores.
    [Fact]
    public async Task ALeaseOfAHolderThisAgentHasNoRecordOf_IsTakenOverWithTheNextEpoch()
    {
        h.Store("node-b", 50);
        await h.GetAsync();
        h.Forget("node-b");
        var held = await h.HoldAsync(0);
        Assert.Equal((RoleHoldOutcome.Held, 51UL), (held.Outcome, held.Epoch));
    }

    [Fact]
    public async Task ATake_GoesNoFurtherPastTheHubsEpochThanAHubAccepts()
    {
        h.Store("node-b", 5000);
        await h.GetAsync();
        h.Clock.Advance(10 * Minute);
        h.Hub.Clear();
        Assert.Equal(1024UL, (await h.HoldAsync(0)).Epoch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATake_GoesAboveAVoidLeaseSeenOnAnotherHub(bool restart)
    {
        h.Store("node-b", 50);
        await h.GetAsync();
        h.Revoke("node-b");
        h.Hub.Clear();
        if (restart)
        {
            h.Restart();
            await h.LoadAsync();
        }

        Assert.Equal(51UL, (await h.HoldAsync(0)).Epoch);
    }

    // Agent and hub on one machine whose clock ran a year ahead for a while.
    [Fact]
    public async Task AfterAClockThatWasFarAhead_TheHolderCanTakeTheRoleAgain()
    {
        h.Hub.Set(LeaseHarness.Role, h.Lease("node-a", 3, TimeSpan.FromDays(-365)));
        Assert.Equal(RoleHoldOutcome.NoAnswer, (await h.HoldAsync(3)).Outcome);
        var held = await h.HoldAsync(0);
        Assert.Equal((RoleHoldOutcome.Held, 4UL, h.Now), (held.Outcome, held.Epoch, held.RenewedAtUnixMs));
        h.Clock.Advance(Minute);
        Assert.Equal(RoleHoldOutcome.Held, (await h.HoldAsync(4)).Outcome);
    }

    // This node's clock is a day behind, so a live lease looks like one from the future. The hub would store this node's
    // lease as a day old, which every reader takes as over: it says no, and why.
    [Fact]
    public async Task WithThisNodesClockBehind_TheHubRefusesTheTakeAndSaysWhy()
    {
        h.Hub.Ahead = TimeSpan.FromDays(1);
        h.Hub.Set(LeaseHarness.Role, h.Lease("node-b", 3, TimeSpan.FromDays(-1)));
        h.Clock.Advance(10 * Minute);
        var take = await h.HoldAsync(0);
        Assert.Equal((RoleHoldOutcome.NoAnswer, "refused by the hub: renewed_at is behind this hub's clock"), (take.Outcome, take.Reason));
    }

    [Fact]
    public async Task AnAcceptedPutThatTheAnsweringHubDoesNotHave_IsNotHeld()
    {
        h.Hub.StoresElsewhere = true;
        Assert.Equal((RoleHoldOutcome.NoAnswer, 1), ((await h.HoldAsync(0)).Outcome, h.Hub.Puts));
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
    public async Task APutTheHubRefuses_IsNoAnswer()
    {
        await h.HoldAsync(0);
        h.Hub.Ahead = -5 * Minute;
        h.Clock.Advance(Minute);
        var renewal = await h.HoldAsync(1);
        Assert.Equal((RoleHoldOutcome.NoAnswer, "refused by the hub: renewed_at is in the future"), (renewal.Outcome, renewal.Reason));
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

    [Fact]
    public async Task TheService_ServesExactlyItsRolesSubject()
    {
        var service = new RoleHoldService(RealScope.Scope, LeaseHarness.Role, h.Holder(), _ => Task.CompletedTask);
        Assert.Equal(("local.v1.ctl.role.hold.scope-a.dispatcher", "_INBOX_"), (service.Handler.Subject, service.Handler.ReplyPrefix));
        Assert.Equal(RoleHoldOutcome.Held, (await service.HoldAsync(new RoleHold().ToByteArray(), CancellationToken.None)).Outcome);
        Assert.Equal(RoleHoldOutcome.NoAnswer, (await service.HoldAsync([0xff], CancellationToken.None)).Outcome);
    }
}
