namespace Thalmesh.Agent.Receive;

/// <summary>What became of one mailbox message. Every outcome lets the mailbox message be acked.</summary>
public enum ReceiveOutcome
{
    /// <summary>Filed in INBOX and acked end to end.</summary>
    Filed,

    /// <summary>Filed before; acked again.</summary>
    Duplicate,

    /// <summary>An end-to-end ack, applied to the outbox.</summary>
    Ack,

    /// <summary>Dropped by a receiver rule; not acked end to end.</summary>
    Dropped,
}
