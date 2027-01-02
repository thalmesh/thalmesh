import Foundation

/// A sealed message the outbox keeps until its destination acks it or it expires.
public struct OutboxEntry: Equatable, Sendable {
    /// The scope it was sent in.
    public let scope: String
    /// The sealed envelope's `envelope_id`.
    public let envelopeID: Data
    /// The destination node.
    public let node: String
    /// The key id of the destination's identity key when it was sealed; nil in an entry an older version filed.
    public let nodeKeyID: Data?
    /// The subject to publish on.
    public let subject: String
    /// The sealed envelope bytes; every resend sends exactly these.
    public let payload: Data
    /// When the body expires (the receiver allows its clock skew on top).
    public let deadline: Int64
    /// A once message is published a single time and never resent.
    public let once: Bool
    /// When it was last published (or filed, before the first publish), unix ms.
    public var lastSent: Int64
    /// How often it has been published.
    public var attempts: Int
    /// How long after `lastSent` the next resend is due, ms.
    public var interval: Int64
    /// The place in the ordered lane; nil for an unordered message.
    var slot: LaneSlot?

    /// Creates an entry.
    public init(
        scope: String, envelopeID: Data, node: String, nodeKeyID: Data?, subject: String, payload: Data,
        deadline: Int64, once: Bool, lastSent: Int64, attempts: Int = 0, interval: Int64
    ) {
        self.scope = scope
        self.envelopeID = envelopeID
        self.node = node
        self.nodeKeyID = nodeKeyID
        self.subject = subject
        self.payload = payload
        self.deadline = deadline
        self.once = once
        self.lastSent = lastSent
        self.attempts = attempts
        self.interval = interval
    }

    /// The hub's dedup id for this envelope.
    var messageID: String {
        envelopeID.lowerHex
    }
}
