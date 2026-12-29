import Foundation

/// The envelope a sender should get an end-to-end ack for.
public struct AckTarget: Equatable, Sendable {
    /// The sender node to ack to.
    public let node: String
    /// The `envelope_id` of the envelope being acked.
    public let envelopeID: Data

    /// Creates a target.
    public init(node: String, envelopeID: Data) {
        self.node = node
        self.envelopeID = envelopeID
    }
}
