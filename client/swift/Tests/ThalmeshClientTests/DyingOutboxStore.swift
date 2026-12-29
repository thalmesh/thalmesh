import Foundation

@testable import ThalmeshClient

/// An outbox store that counts its writes and refuses every write after the allowed ones, as a process that
/// is killed between two store calls would never make them.
actor DyingOutboxStore: OutboxStore {
    let inner = InMemoryOutboxStore()
    private(set) var writes = 0
    private var allowed = Int.max

    /// Allows `count` more writes; the next one throws.
    func allowWrites(_ count: Int) {
        allowed = writes + count
    }

    private func write() throws {
        guard writes < allowed else {
            throw StoreFailure()
        }
        writes += 1
    }

    func put(_ entry: OutboxEntry) async throws {
        try write()
        await inner.put(entry)
    }

    func entry(scope: String, envelopeID: Data) async throws -> OutboxEntry? {
        await inner.entry(scope: scope, envelopeID: envelopeID)
    }

    func markSent(
        scope: String, envelopeID: Data, lastSent: Int64, schedule: OutboxSchedule, attemptsDelta: Int
    ) async throws -> Bool {
        try write()
        return await inner.markSent(
            scope: scope, envelopeID: envelopeID, lastSent: lastSent, schedule: schedule, attemptsDelta: attemptsDelta)
    }

    func remove(scope: String, envelopeID: Data) async throws -> OutboxEntry? {
        try write()
        return await inner.remove(scope: scope, envelopeID: envelopeID)
    }

    func entries(scope: String) async throws -> [OutboxEntry] {
        await inner.entries(scope: scope)
    }

    func nextSeq(scope: String, lane: String) async throws -> UInt64 {
        try write()
        return await inner.nextSeq(scope: scope, lane: lane)
    }
}
