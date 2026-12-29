import Foundation

@testable import ThalmeshClient

/// Keeps what the receiver hands over.
final class RecordingSink: DeliverySink, @unchecked Sendable {
    private let lock = NSLock()
    private var all: [Delivery] = []

    var deliveries: [Delivery] {
        lock.withLock { all }
    }

    /// The seqs delivered, in order.
    var seqs: [UInt64] {
        deliveries.map(\.body.seq)
    }

    func deliver(_ delivery: Delivery) async {
        lock.withLock { all.append(delivery) }
    }
}

/// Keeps the acks the receiver passes on.
final class RecordingAckSink: AckSink, @unchecked Sendable {
    private let lock = NSLock()
    private var all: [(ids: [Data], node: String, scope: String)] = []

    var calls: [(ids: [Data], node: String, scope: String)] {
        lock.withLock { all }
    }

    func acked(_ envelopeIDs: [Data], by node: String, scope: String) async {
        lock.withLock { all.append((envelopeIDs, node, scope)) }
    }
}
