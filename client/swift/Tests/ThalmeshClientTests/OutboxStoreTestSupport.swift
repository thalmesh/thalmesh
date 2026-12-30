import Foundation

@testable import ThalmeshClient

/// The envelope id of test entry `number`.
func outboxTestID(_ number: Int) -> Data {
    Data("envelope-\(number)".utf8)
}

/// An outbox entry for the store tests; the payload is derived from `number`, so a test can tell it back.
func outboxTestEntry(
    _ number: Int, scope: String = "scope-a", node: String = "node-b", lastSent: Int64 = 0, attempts: Int = 0,
    interval: Int64 = 600_000, once: Bool = false, nodeKeyID: Data? = Data(repeating: 7, count: 16),
    deadline: Int64 = 9_000_000
) -> OutboxEntry {
    OutboxEntry(
        scope: scope, envelopeID: outboxTestID(number), node: node, nodeKeyID: nodeKeyID, subject: "mail.\(node)",
        payload: Data("payload-\(number)".utf8) + Data([0, 255, 0]), deadline: deadline, once: once,
        lastSent: lastSent, attempts: attempts, interval: interval)
}
