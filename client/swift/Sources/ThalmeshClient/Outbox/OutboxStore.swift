import Foundation

/// The outbox's state: sealed messages not yet acked, and the lane counters.
///
/// Every call must be one atomic write, and `put` must be durable when it returns, so a kill between two calls
/// never loses an entry. A publish needs a single write (`markSent`). `SQLiteOutboxStore` is the durable
/// implementation, `InMemoryOutboxStore` the one for tests and tools.
public protocol OutboxStore: Sendable {
    /// Files `entry`, replacing one with the same scope and envelope id.
    func put(_ entry: OutboxEntry) async throws

    /// The entry of `envelopeID`, nil when there is none.
    func entry(scope: String, envelopeID: Data) async throws -> OutboxEntry?

    /// Records a publish attempt of the entry as one atomic read-modify-write: `entry.marked(lastSent:schedule:
    /// attemptsDelta:)` applied to the stored entry, not to a copy read earlier. Returns false and writes
    /// nothing when the entry is gone (acked meanwhile), so a publish never brings back an acked entry.
    func markSent(
        scope: String, envelopeID: Data, lastSent: Int64, schedule: OutboxSchedule, attemptsDelta: Int
    ) async throws -> Bool

    /// Removes the entry and returns it; nil when it was not filed.
    func remove(scope: String, envelopeID: Data) async throws -> OutboxEntry?

    /// Every entry of the scope, the least recently sent first.
    func entries(scope: String) async throws -> [OutboxEntry]

    /// The next seq of the ordered lane: 1 for a new lane, then one more each call. It never restarts or repeats.
    func nextSeq(scope: String, lane: String) async throws -> UInt64
}
