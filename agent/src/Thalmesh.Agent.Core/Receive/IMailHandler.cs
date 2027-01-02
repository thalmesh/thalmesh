namespace Thalmesh.Agent.Receive;

/// <summary>What the mailbox puller hands pulled messages to (<see cref="MailReceiver"/>).</summary>
public interface IMailHandler
{
    /// <summary>Handles one mailbox message; a storage error throws, so the message stays unacked.</summary>
    Task<ReceiveOutcome> HandleAsync(string subject, byte[] data, CancellationToken ct = default);

    /// <summary>A hub of scope answered; drained when it has no more mail for us.</summary>
    Task HeardAsync(string scope, bool drained = false, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Sends every queued end-to-end ack now.</summary>
    Task FlushAcksAsync(CancellationToken ct = default);
}
