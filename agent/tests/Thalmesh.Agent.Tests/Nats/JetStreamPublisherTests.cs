using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Nats;

/// <summary>A scope without a connection is retried later, never dropped: the client was already told QUEUED.</summary>
public sealed class JetStreamPublisherTests
{
    [Fact]
    public async Task AScopeWithoutAConnection_IsFailedNotFinal()
    {
        var publisher = new JetStreamPublisher(_ => null, TimeSpan.FromSeconds(1));
        Assert.Equal(PublishOutcome.Failed, await publisher.PublishAsync("scope-x.node.mbx0000000000b.in", "00", [1], CancellationToken.None));
    }
}
