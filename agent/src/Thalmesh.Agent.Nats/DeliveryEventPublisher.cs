using Google.Protobuf;
using System.Threading.Channels;
using NATS.Client.Core;
using Thalmesh.Agent.Outbox;
using Thalmesh.Messaging;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// Publishes each phase change of a sent envelope on local.v1.evt.delivery.{scope} (core publish). The outbox
/// calls OnChange inside its gate, so changes are queued and published by <see cref="RunAsync"/>.
/// </summary>
public sealed class DeliveryEventPublisher(INatsConnection local) : IDeliveryEvents
{
    private readonly Channel<DeliveryEvent> queue = Channel.CreateUnbounded<DeliveryEvent>(new UnboundedChannelOptions { SingleReader = true });

    /// <inheritdoc/>
    public void OnChange(DeliveryEvent change) => queue.Writer.TryWrite(change);

    /// <summary>Publishes queued changes until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        await foreach (var change in queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                await local.PublishAsync(Subjects.LocalEvtDelivery(change.Scope), LocalProto.ToProto(change).ToByteArray(), cancellationToken: ct);
            }
            catch (NatsException)
            {
                // An event is a hint; the state stays queryable on local.v1.ctl.envelope.get.
            }
        }
    }
}
