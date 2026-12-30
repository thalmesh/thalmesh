using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Receive;
using Thalmesh.Messaging;

namespace Thalmesh.Agent.Nats;

/// <summary>Publishes verified Bodies into the node's LOCAL_IN stream (contracts 2.3).</summary>
public sealed class LocalInDelivery(INatsJSContext local) : ILocalDelivery
{
    /// <summary>
    /// The header with the key id of the identity key that signed the Body, 32 lower-case hex digits. It is left out when
    /// the signer is not known. A client cannot set or change it, but it can make the server
    /// store a message again, header included (contracts 2.5).
    /// </summary>
    public const string SignerKeyIdHeader = "Thalmesh-Signer-Key-Id";

    /// <inheritdoc/>
    public async Task<bool> DeliverAsync(string scope, string kind, string senderNode, string signerKeyId, string idHex, byte[] body, CancellationToken ct)
    {
        try
        {
            var ack = await local.PublishAsync(
                Subjects.LocalIn(scope, kind),
                body,
                NatsRawSerializer<byte[]>.Default,
                new NatsJSPubOpts { MsgId = scope + "." + senderNode + "." + idHex },
                signerKeyId.Length > 0 ? new NatsHeaders { [SignerKeyIdHeader] = signerKeyId } : null,
                cancellationToken: ct);
            return ack.Error is null;
        }
        catch (NatsException)
        {
            return false;
        }
    }
}
