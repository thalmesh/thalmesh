using System.Text;
using System.Text.Json.Nodes;
using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Storage;
using Thalmesh.Agent.Tests.Fakes;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>
/// The key that signed a Body goes with it to LOCAL_IN (contracts 2.5), also after a restart, and a Body whose signer's
/// key was replaced while it waited is not delivered.
/// </summary>
public sealed class SignerKeyTests
{
    private static readonly string KeyOfB = FakeRoster.IdentityKeyOf("scope-a", "node-b");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeliveredBody_CarriesTheKeyThatSignedIt(bool unordered)
    {
        var h = new ReceiveHarness();
        await h.HandleAsync((await h.FromBAsync(unordered: unordered)).Bytes);
        Assert.Equal([KeyOfB], h.Delivery.SignerKeyIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARedeliveryAfterARestart_StillCarriesIt(bool unordered)
    {
        var h = new ReceiveHarness();
        h.Delivery.Down = true;
        await h.HandleAsync((await h.FromBAsync(unordered: unordered)).Bytes);
        h.Restart();
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([KeyOfB], h.Delivery.SignerKeyIds);
    }

    [Fact]
    public async Task ABodyWhoseSendersKeyWasReplacedMeanwhile_IsNotDeliveredAndTheLaneGoesOn()
    {
        var h = new ReceiveHarness();
        var first = (await h.FromBAsync()).Bytes;
        h.Delivery.Down = true;
        await h.HandleAsync(first);
        h.Roster.ReEnrolled("node-b", new string('0', 32));
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(h.Delivery.Delivered);
        Assert.Equal(1, h.Receiver.Counters.Dropped["sender's key replaced before delivery"]);
        Assert.Equal(1UL, (await new LaneStore(h.LanesBucket).GetAsync("scope-a.node-b.main")).Floor);
    }

    [Fact]
    public async Task AnUnorderedBodyWhoseSendersKeyWasReplacedMeanwhile_IsNotDelivered()
    {
        var h = new ReceiveHarness();
        h.Delivery.Down = true;
        await h.HandleAsync((await h.FromBAsync(unordered: true)).Bytes);
        h.Roster.ReEnrolled("node-b", new string('0', 32));
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Empty(h.Delivery.Delivered);
    }

    [Fact]
    public async Task ARecordFiledWithoutAKey_IsDeliveredWithAnUnknownSigner()
    {
        var h = new ReceiveHarness();
        var (bytes, body) = await h.FromBAsync();
        h.Delivery.Down = true;
        await h.HandleAsync(bytes);
        await DropFieldAsync(h.InboxBucket, InboxStore.Key("scope-a", "node-b", ReceiveHarness.Hex(body)), "signer_key_id");

        h.Restart();
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([string.Empty], h.Delivery.SignerKeyIds);
    }

    // Rewrites a stored record as an agent that did not know the field wrote it.
    internal static async Task DropFieldAsync(MemoryKvBucket bucket, string key, string field)
    {
        var json = JsonNode.Parse((await bucket.GetAsync(key))!.Value)!.AsObject();
        Assert.True(json.Remove(field));
        await bucket.PutAsync(key, Encoding.UTF8.GetBytes(json.ToJsonString()));
    }
}
