namespace Thalmesh.Agent.Outbox;

/// <summary>Publishes a sealed envelope to its mailbox subject on the scope's hubs.</summary>
public interface IEnvelopePublisher
{
    /// <summary>Publishes with msgId as the JetStream Nats-Msg-Id.</summary>
    Task<PublishOutcome> PublishAsync(string subject, string msgId, byte[] envelope, CancellationToken ct);
}
