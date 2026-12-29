using Thalmesh.Agent.Receive;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>Receiver rules the agent checks around Open (2, 6, 7, 10). A drop files nothing and acks nothing.</summary>
public sealed class ReceiverRuleTests
{
    [Fact]
    public async Task SubjectScopeMustMatchTheHeader()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync();
        await AssertDroppedAsync(h, bytes, "scope", "work.node.mbx0000000000a.in");
    }

    [Fact]
    public async Task AnotherNodesMailbox_IsDropped()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync();
        await AssertDroppedAsync(h, bytes, "destination", "scope-a.node.mbx0000000000c.in");
    }

    [Fact]
    public async Task ABodyAddressedElsewhere_IsDropped()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(tweak: b => b.Destination = new Destination { Mailbox = "mbx0000000000c" });
        await AssertDroppedAsync(h, bytes, "destination");
    }

    [Fact]
    public async Task NotSealedToAnOwnKey_IsDropped()
    {
        var h = new ReceiveHarness();
        h.Crypto.OwnKeys.Clear();
        var (bytes, _) = await h.FromBAsync();
        await AssertDroppedAsync(h, bytes, "no own epoch key");
    }

    [Fact]
    public async Task Expired_IsDroppedAfterTheSkew()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(tweak: b => b.ExpiresAtUnixMs = b.SentAtUnixMs + 60_000);
        h.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(ReceiveOutcome.Filed, await h.HandleAsync(bytes));

        var h2 = new ReceiveHarness();
        var (late, _) = await h2.FromBAsync(tweak: b => b.ExpiresAtUnixMs = b.SentAtUnixMs + 60_000);
        h2.Clock.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromMilliseconds(1));
        await AssertDroppedAsync(h2, late, "expired");
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(2u)]
    public async Task UnknownSchemaMajor_IsDropped(uint major)
    {
        var h = new ReceiveHarness();
        var envelope = Envelope.Parser.ParseFrom((await h.FromBAsync()).Bytes);
        envelope.Header.SchemaMajor = major;
        await AssertDroppedAsync(h, Google.Protobuf.MessageExtensions.ToByteArray(envelope), "schema");
    }

    [Fact]
    public async Task Garbage_IsDropped()
    {
        var h = new ReceiveHarness();
        await AssertDroppedAsync(h, [0xff, 0xff, 0xff], "malformed");
    }

    [Fact]
    public async Task ALaneThatIsNotAToken_IsDropped()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(tweak: b => b.Lane = "../x");
        await AssertDroppedAsync(h, bytes, "bad lane");
    }

    [Fact]
    public async Task UnknownKind_IsFiledAndAckedButNotDelivered()
    {
        var h = new ReceiveHarness();
        var (bytes, body) = await h.FromBAsync(tweak: b => b.Kind = "future.kind");
        Assert.Equal(ReceiveOutcome.Filed, await h.HandleAsync(bytes));
        await h.TickAsync(TimeSpan.FromSeconds(2));

        Assert.Empty(h.Delivery.Delivered);
        Assert.Equal(1, h.Receiver.Counters.UnknownKinds);
        Assert.Equal([[ReceiveHarness.Hex(body)]], h.AcksToB());
    }

    private static async Task AssertDroppedAsync(ReceiveHarness h, byte[] bytes, string reason, string subject = ReceiveHarness.Subject)
    {
        Assert.Equal(ReceiveOutcome.Dropped, await h.HandleAsync(bytes, subject));
        await h.TickAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, h.Receiver.Counters.Dropped[reason]);
        Assert.Equal(0, h.InboxBucket.Count);
        Assert.Empty(h.AcksToB());
        Assert.Empty(h.Delivery.Delivered);
    }
}
