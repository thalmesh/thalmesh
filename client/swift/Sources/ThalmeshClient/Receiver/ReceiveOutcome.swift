import Foundation

/// The result of `Receiver.receive`. The caller acks the hub message unless the result is a retryable drop
/// (`DropReason.isRetryable`); `ackTo` says whether the sender is to be told, and who.
public struct ReceiveOutcome: Equatable, Sendable {
    /// What became of the envelope.
    public let result: ReceiveResult
    /// Set exactly when `result.wantsAck`.
    public let ackTo: AckTarget?

    /// Creates an outcome; `ackTo` is nil unless the sender is to be acked.
    public init(result: ReceiveResult, ackTo: AckTarget? = nil) {
        self.result = result
        self.ackTo = ackTo
    }

    static func dropped(_ reason: DropReason) -> ReceiveOutcome {
        ReceiveOutcome(result: .dropped(reason))
    }
}
