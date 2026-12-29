import Foundation

/// A sealed envelope with what is needed to publish it.
public struct SealedMessage: Equatable, Sendable {
    /// The serialized `TMEnvelope`.
    public let payload: Data
    /// The destination's mailbox subject.
    public let subject: String
    /// The `envelope_id` stamped into the body.
    public let envelopeID: Data
    /// The moment the body expires (the receiver allows its clock skew on top).
    public let deadline: Int64

    /// The hub's dedup id: lowercase hex of the envelope id.
    public var messageID: String {
        envelopeID.lowerHex
    }

    /// Creates a sealed message.
    public init(payload: Data, subject: String, envelopeID: Data, deadline: Int64) {
        self.payload = payload
        self.subject = subject
        self.envelopeID = envelopeID
        self.deadline = deadline
    }
}
