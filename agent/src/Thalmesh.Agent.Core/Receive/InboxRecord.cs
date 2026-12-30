namespace Thalmesh.Agent.Receive;

/// <summary>
/// One filed envelope in the INBOX bucket. Creating it is the dedup (contracts 3.4); the Body bytes stay until the
/// envelope was delivered to LOCAL_IN, so one waiting behind a gap survives a restart.
/// </summary>
public sealed record InboxRecord
{
    /// <summary>When it was filed, unix ms.</summary>
    public long FiledAtMs { get; init; }

    /// <summary>Message kind.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Sender lane.</summary>
    public string Lane { get; init; } = string.Empty;

    /// <summary>Seq on an ordered lane, 0 on an unordered one.</summary>
    public ulong Seq { get; init; }

    /// <summary>Its deadline (rule 7), unix ms.</summary>
    public long DeadlineMs { get; init; }

    /// <summary>
    /// Key id of the identity key that signed it, 32 lower-case hex digits. Empty in a record filed by an agent that did
    /// not store it: the signer is then unknown.
    /// </summary>
    public string SignerKeyId { get; init; } = string.Empty;

    /// <summary>Handed to LOCAL_IN (or settled as unknown kind or skipped).</summary>
    public bool Delivered { get; init; }

    /// <summary>The serialized Body until delivered; empty after.</summary>
    public byte[] Body { get; init; } = [];
}
