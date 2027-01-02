import Foundation

/// An `OutboxStore` that remembers which envelope an idempotency key filed, also after the entry is gone.
protocol KeyedOutboxStore: OutboxStore {
    /// The envelope filed under `key` after `since`, unix ms; nil when there is none.
    func envelopeID(scope: String, key: String, since: Int64) async throws -> Data?

    /// Files `entry` and its key in one atomic write, and forgets the keys filed up to `since`.
    func put(_ entry: OutboxEntry, key: String, filed: Int64, forgettingBefore since: Int64) async throws
}
