using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Receive;
using Thalmesh.Messaging;

namespace Thalmesh.Agent.Nats;

/// <summary>Publishes verified Bodies into the node's LOCAL_IN stream (contracts 2.3).</summary>
public sealed class LocalInDelivery(INatsJSContext local) : ILocalDelivery
{
    /// <inheritdoc/>
    public async Task<bool> DeliverAsync(string scope, string kind, string senderNode, string idHex, byte[] body, CancellationToken ct)
    {
        try
        {
            var ack = await local.PublishAsync(
                Subjects.LocalIn(scope, kind),
                body,
                NatsRawSerializer<byte[]>.Default,
                new NatsJSPubOpts { MsgId = senderNode + "." + idHex },
                cancellationToken: ct);
            return ack.Error is null;
        }
        catch (NatsException)
        {
            return false;
        }
    }
}
