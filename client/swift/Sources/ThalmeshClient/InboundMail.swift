import Foundation

/// One message pulled from the mailbox.
public struct InboundMail: Sendable {
    /// The subject it was published on.
    public let subject: String
    /// The sealed envelope bytes (empty when the message had no payload).
    public let payload: Data
    /// Position in the hub's `MAIL` stream.
    public let streamSequence: UInt64
    /// How often the hub has delivered it, 1 for the first time. More than 1 means an earlier copy was not acked.
    public let delivered: UInt64
    /// Tells the hub the message is handled. Call it only after the envelope is filed; the ack is
    /// fire-and-forget, so `flush()` before the app suspends.
    public let ack: @Sendable () async throws -> Void

    /// Creates a message; the transport does this.
    public init(
        subject: String,
        payload: Data,
        streamSequence: UInt64,
        delivered: UInt64,
        ack: @escaping @Sendable () async throws -> Void
    ) {
        self.subject = subject
        self.payload = payload
        self.streamSequence = streamSequence
        self.delivered = delivered
        self.ack = ack
    }
}
