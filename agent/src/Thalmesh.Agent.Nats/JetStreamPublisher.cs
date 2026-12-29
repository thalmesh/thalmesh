using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// Publishes sealed envelopes to their mailbox subject on the scope's account and waits for the MAIL stream's
/// PubAck (contracts 3.2): a PubAck, duplicate or not, means stored. The scope is the subject's first token.
/// </summary>
public sealed class JetStreamPublisher(Func<string, INatsJSContext?> scopes, TimeSpan timeout) : IEnvelopePublisher
{
    /// <inheritdoc/>
    public async Task<PublishOutcome> PublishAsync(string subject, string msgId, byte[] envelope, CancellationToken ct)
    {
        var js = scopes(subject[..subject.IndexOf('.', StringComparison.Ordinal)]);
        if (js is null)
        {
            // No connection for that scope (yet): retried, never dropped, since the client was told QUEUED.
            return PublishOutcome.Failed;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var ack = await js.PublishAsync(subject, envelope, NatsRawSerializer<byte[]>.Default, new NatsJSPubOpts { MsgId = msgId }, cancellationToken: cts.Token);
            return ack.Error is null ? PublishOutcome.Stored : PublishOutcome.Failed;
        }
        catch (Exception e) when (e is NatsException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return PublishOutcome.Failed;
        }
    }
}
