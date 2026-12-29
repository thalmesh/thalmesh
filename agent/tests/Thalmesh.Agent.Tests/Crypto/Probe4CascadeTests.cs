using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Storage;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>
/// P4-4 from the fourth security review: a root revocation purges only what the revoked key signed itself, so a node
/// of a root-revoked admin, re-signed by another admin, keeps its epoch records whatever the arrival order.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class Probe4CascadeTests : IDisposable
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly RealScope scope = new(new Dictionary<string, string> { ["node-a"] = "mbx0000000000a", ["node-b"] = "mbx0000000000b" }, 1_800_000_000_000);

    public void Dispose() => scope.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P4_4_ReSignedNodeKeepsItsEpochWhateverTheOrder(bool revocationFirst)
    {
        var copy = new RosterCopy(new Dictionary<string, RootKey> { [RealScope.Scope] = scope.Root }, new Dictionary<string, IKvBucket> { [RealScope.Scope] = new MemoryKvBucket("ROSTER") }, clock);
        await copy.OfferAsync(RealScope.Scope, scope.Records);
        var revokeA = scope.Revocation("root", scope.AdminA, string.Empty);
        var reSigned = scope.NodeRecordBy("b", "node-b", 1_800_000_000_000);
        foreach (var record in revocationFirst ? new[] { revokeA, reSigned } : [reSigned, revokeA])
        {
            await copy.OfferAsync(RealScope.Scope, [record]);
        }

        var roster = RosterLoader.Load(scope.Root, copy.Records(RealScope.Scope), clock.GetUtcNow().ToUnixTimeMilliseconds()).Roster;
        Assert.True(roster.TryGetNode("node-b", out _), "node-b valid via admin b");
        Assert.True(roster.TryGetCurrentEpochKey("node-b", out _), "node-b's epoch record must survive (order " + (revocationFirst ? "revocation first" : "re-sign first") + ")");
    }
}
