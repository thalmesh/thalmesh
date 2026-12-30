import XCTest

@testable import ThalmeshClient

/// The contract of `OutboxStore`, written once. A subclass supplies the store under test in `makeStore()`, so
/// every implementation is held to the same behaviour.
class OutboxStoreContractTests: XCTestCase {
    /// The base class itself has nothing to run; only its subclasses do.
    override class var defaultTestSuite: XCTestSuite {
        self == OutboxStoreContractTests.self ? XCTestSuite(name: "OutboxStoreContractTests (base)") : super.defaultTestSuite
    }

    /// A fresh, empty store of the implementation under test.
    func makeStore() async throws -> any OutboxStore {
        fatalError("subclasses override makeStore()")
    }

    func testPutThenEntryReturnsTheSameEntry() async throws {
        let store = try await makeStore()
        let filed = outboxTestEntry(1, attempts: 3, once: true)
        try await store.put(filed)
        let found = try await store.entry(scope: filed.scope, envelopeID: filed.envelopeID)
        XCTAssertEqual(found, filed)
    }

    func testAnEntryWithoutTheNodesKeyStaysWithoutIt() async throws {
        let store = try await makeStore()
        let filed = outboxTestEntry(1, nodeKeyID: nil)
        try await store.put(filed)
        let found = try await store.entry(scope: filed.scope, envelopeID: filed.envelopeID)
        XCTAssertEqual(found, filed)
    }

    func testPutReplacesTheEntryOfTheSameScopeAndID() async throws {
        let store = try await makeStore()
        try await store.put(outboxTestEntry(1))
        try await store.put(outboxTestEntry(1, node: "node-z", attempts: 7))
        let found = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(1))
        let all = try await store.entries(scope: "scope-a")
        XCTAssertEqual(found?.node, "node-z")
        XCTAssertEqual(found?.attempts, 7)
        XCTAssertEqual(all.count, 1)
    }

    func testTheSameIDInAnotherScopeIsAnotherEntry() async throws {
        let store = try await makeStore()
        try await store.put(outboxTestEntry(1))
        try await store.put(outboxTestEntry(1, scope: "scope-b"))
        let removed = try await store.remove(scope: "scope-a", envelopeID: outboxTestID(1))
        let other = try await store.entry(scope: "scope-b", envelopeID: outboxTestID(1))
        XCTAssertEqual(removed?.scope, "scope-a")
        XCTAssertNotNil(other)
    }

    func testAMissingEntryIsNil() async throws {
        let store = try await makeStore()
        let found = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(9))
        XCTAssertNil(found)
    }

    func testRemoveReturnsTheEntryOnceAndNilAfter() async throws {
        let store = try await makeStore()
        let filed = outboxTestEntry(1)
        try await store.put(filed)
        let first = try await store.remove(scope: "scope-a", envelopeID: filed.envelopeID)
        let second = try await store.remove(scope: "scope-a", envelopeID: filed.envelopeID)
        let found = try await store.entry(scope: "scope-a", envelopeID: filed.envelopeID)
        XCTAssertEqual(first, filed)
        XCTAssertNil(second)
        XCTAssertNil(found)
    }

    func testEntriesAreTheScopesOwnLeastRecentlySentFirstThenByID() async throws {
        let store = try await makeStore()
        try await store.put(outboxTestEntry(3, lastSent: 50))
        try await store.put(outboxTestEntry(2, lastSent: 10))
        try await store.put(outboxTestEntry(1, lastSent: 50))
        try await store.put(outboxTestEntry(4, scope: "scope-b", lastSent: 1))
        let all = try await store.entries(scope: "scope-a")
        XCTAssertEqual(all.map(\.envelopeID), [outboxTestID(2), outboxTestID(1), outboxTestID(3)])
        let none = try await store.entries(scope: "scope-c")
        XCTAssertEqual(none, [])
    }

    func testMarkSentRestartMovesTheScheduleAndCountsTheAttempt() async throws {
        let store = try await makeStore()
        try await store.put(outboxTestEntry(1, lastSent: 100, interval: 600))
        let marked = try await store.markSent(
            scope: "scope-a", envelopeID: outboxTestID(1), lastSent: 900, schedule: .restart(1200), attemptsDelta: 1)
        let found = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(1))
        XCTAssertTrue(marked)
        XCTAssertEqual([found?.lastSent, found?.interval], [900, 1200])
        XCTAssertEqual(found?.attempts, 1)
    }

    func testMarkSentBackOffDoublesUpToTheCapWhenObservedMatches() async throws {
        let store = try await makeStore()
        try await store.put(outboxTestEntry(1, lastSent: 100, interval: 600))
        _ = try await store.markSent(
            scope: "scope-a", envelopeID: outboxTestID(1), lastSent: 200,
            schedule: .backOff(observed: 100, cap: 1000), attemptsDelta: 1)
        let doubled = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(1))
        XCTAssertEqual([doubled?.lastSent, doubled?.interval], [200, 1000])
    }

    func testMarkSentBackOffLeavesAReschedulingThatHappenedMeanwhile() async throws {
        let store = try await makeStore()
        try await store.put(outboxTestEntry(1, lastSent: 150, interval: 600))
        let marked = try await store.markSent(
            scope: "scope-a", envelopeID: outboxTestID(1), lastSent: 200,
            schedule: .backOff(observed: 100, cap: 5000), attemptsDelta: 1)
        let found = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(1))
        XCTAssertTrue(marked)
        XCTAssertEqual([found?.lastSent, found?.interval], [150, 600])
        XCTAssertEqual(found?.attempts, 1)
    }

    func testMarkSentOfAVanishedEntryReturnsFalseAndWritesNothing() async throws {
        let store = try await makeStore()
        let marked = try await store.markSent(
            scope: "scope-a", envelopeID: outboxTestID(1), lastSent: 1, schedule: .restart(5), attemptsDelta: 1)
        let found = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(1))
        XCTAssertFalse(marked)
        XCTAssertNil(found)
    }

    func testNextSeqStartsAtOneAndCountsPerScopeAndLane() async throws {
        let store = try await makeStore()
        var seen: [UInt64] = []
        for _ in 0..<3 {
            seen.append(try await store.nextSeq(scope: "scope-a", lane: "chat"))
        }
        let other = try await store.nextSeq(scope: "scope-a", lane: "files")
        let otherScope = try await store.nextSeq(scope: "scope-b", lane: "chat")
        XCTAssertEqual(seen, [1, 2, 3])
        XCTAssertEqual([other, otherScope], [1, 1])
    }

    func testNextSeqNeverRepeatsUnderConcurrentCalls() async throws {
        let store = try await makeStore()
        let seqs = try await withThrowingTaskGroup(of: UInt64.self) { group in
            for _ in 0..<50 {
                group.addTask { try await store.nextSeq(scope: "scope-a", lane: "chat") }
            }
            return try await group.reduce(into: [UInt64]()) { $0.append($1) }
        }
        XCTAssertEqual(Set(seqs).count, 50)
        XCTAssertEqual(seqs.max(), 50)
    }

    func testRemovingEntriesDoesNotRewindTheSeq() async throws {
        let store = try await makeStore()
        _ = try await store.nextSeq(scope: "scope-a", lane: "chat")
        try await store.put(outboxTestEntry(1))
        _ = try await store.remove(scope: "scope-a", envelopeID: outboxTestID(1))
        let next = try await store.nextSeq(scope: "scope-a", lane: "chat")
        XCTAssertEqual(next, 2)
    }
}
