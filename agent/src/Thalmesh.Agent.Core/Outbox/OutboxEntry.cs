namespace Thalmesh.Agent.Outbox;

/// <summary>
/// One envelope in the node's OUTBOX bucket, kept until the addressee's end-to-end ack or its deadline.
/// <see cref="Envelope"/> holds the sealed bytes, so every resend republishes exactly what was first sent.
/// </summary>
public sealed record OutboxEntry
{
    /// <summary>Lowercase hex of the 16-byte envelope_id; the Nats-Msg-Id.</summary>
    public required string Id { get; init; }

    /// <summary>Scope the envelope travels in.</summary>
    public required string Scope { get; init; }

    /// <summary>Mailbox subject it is published on.</summary>
    public required string Subject { get; init; }

    /// <summary>Sender lane; sends of one lane go out one at a time, in seq order.</summary>
    public required string Lane { get; init; }

    /// <summary>Seq within an ordered lane (from 1); 0 on an unordered lane.</summary>
    public ulong Seq { get; init; }

    /// <summary>Message kind, for status and logs.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The serialized, sealed Envelope.</summary>
    public required byte[] Envelope { get; init; }

    /// <summary>The node it is sealed to, the only one that may ack it; for a role, the holder when it was sent.</summary>
    public required string AddressedTo { get; init; }

    /// <summary>When the entry was written, unix ms; orders entries across lanes.</summary>
    public long EnqueuedAtMs { get; init; }

    /// <summary>After this moment (unix ms) the entry expires, sent or not.</summary>
    public long DeadlineMs { get; init; }

    /// <summary>A Once request: published until a hub stores it, never resent.</summary>
    public bool Once { get; init; }

    /// <summary>A hub stored it at least once (PUBLISHED).</summary>
    public bool Sent { get; init; }

    /// <summary>Last successful publish, unix ms.</summary>
    public long LastSentAtMs { get; init; }

    /// <summary>Resends since the first send or the addressee's last sign of life; sets the resend interval.</summary>
    public int Resends { get; init; }

    /// <summary>Every publish attempt, failed or not.</summary>
    public uint Attempts { get; init; }

    /// <summary>Hex SHA-256 of the client's idempotency key, if it sent one; rebuilds OUTBOX_IDEM after a crash.</summary>
    public string? IdemHash { get; init; }

    /// <summary>The OUTBOX key: "&lt;scope&gt;.&lt;hex envelope_id&gt;".</summary>
    public string Key => KeyOf(Scope, Id);

    /// <summary>The OUTBOX key of an envelope.</summary>
    public static string KeyOf(string scope, string id) => scope + "." + id;
}
