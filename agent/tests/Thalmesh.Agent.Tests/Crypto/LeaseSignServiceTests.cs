using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>local.v1.ctl.lease.sign: the agent signs only its own lease for a role its NodeRecord allows.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LeaseSignServiceTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope;
    private readonly LeaseSignService service;
    private readonly IdentityRosters rosters;

    public LeaseSignServiceTests()
    {
        scope = new RealScope(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a" }, clock.GetUtcNow().ToUnixTimeMilliseconds(), new Dictionary<string, string[]> { ["node-a"] = ["dispatcher"] });
        rosters = scope.RostersOf("h1", clock);
        var keys = new Dictionary<string, ScopeKeys> { [RealScope.Scope] = ScopeKeys.Load(scope.StateDir("h1"), RealScope.Scope) };
        service = new LeaseSignService(rosters, keys, new Dictionary<string, string> { [RealScope.Scope] = "h1" }, clock);
    }

    public void Dispose() => scope.Dispose();

    [Fact]
    public void ItsOwnLeaseForAnAllowedRole_IsSignedWithItsClock()
    {
        var reply = service.Sign(Lease("hub", "h1", renewedAt: 5).ToByteArray());
        var signed = SignedRecord.Parser.ParseFrom(reply);
        Assert.Equal(RecordType.Lease, signed.Type);
        Assert.True(rosters.Verified(RealScope.Scope)!.TryVerifyLease(signed, out var lease));
        Assert.Equal(("hub", "h1", 3UL, clock.GetUtcNow().ToUnixTimeMilliseconds()), (lease.Role, lease.HolderNode, lease.Epoch, lease.RenewedAtUnixMs));
    }

    [Theory]
    [InlineData("assistant", "h1", RealScope.Scope)]
    [InlineData("hub", "node-a", RealScope.Scope)]
    [InlineData("hub", "h1", "scope-b")]
    public void AnythingElse_IsRefusedWithAnEmptyReply(string role, string holder, string leaseScope)
    {
        var lease = Lease(role, holder, 0);
        lease.Scope = leaseScope;
        Assert.Empty(service.Sign(lease.ToByteArray()));
        Assert.Empty(service.Sign([0xff, 0xff]));
        Assert.Equal(2, service.Refused);
    }

    [Fact]
    public void AnotherRoleThatTheNodeMayHold_IsRefusedToo()
    {
        var own = scope.RostersOf("node-a", clock);
        var keys = new Dictionary<string, ScopeKeys> { [RealScope.Scope] = ScopeKeys.Load(scope.StateDir("node-a"), RealScope.Scope) };
        var node = new LeaseSignService(own, keys, new Dictionary<string, string> { [RealScope.Scope] = "node-a" }, clock);
        Assert.Empty(node.Sign(Lease("dispatcher", "node-a", renewedAt: 5).ToByteArray()));
    }

    [Fact]
    public void TheHandler_AnswersOnlyTheHubsInbox()
    {
        Assert.Equal(("local.v1.ctl.lease.sign", "_INBOX_hub."), (service.Handler.Subject, service.Handler.ReplyPrefix));
    }

    private static LeaseRecord Lease(string role, string holder, long renewedAt) =>
        new() { Scope = RealScope.Scope, Role = role, HolderNode = holder, Epoch = 3, RenewedAtUnixMs = renewedAt };
}
