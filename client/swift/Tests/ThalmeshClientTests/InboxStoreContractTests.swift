import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient

/// The contract of `InboxStore`, written once. A subclass supplies the store under test in `makeStore()`, so
/// every implementation is held to the same behaviour.
class InboxStoreContractTests: XCTestCase {
    /// The base class itself has nothing to run; only its subclasses do.
    override class var defaultTestSuite: XCTestSuite {
        self == InboxStoreContractTests.self ? XCTestSuite(name: "InboxStoreContractTests (base)") : super.defaultTestSuite
    }

    /// A fresh, empty store of the implementation under test.
    func makeStore() async throws -> any InspectableInboxStore {
        fatalError("subclasses override makeStore()")
    }

    private let lane = LaneKey(scope: "scope-a", node: "node-a", lane: "chat")

    private func entry(
        _ key: String, seq: UInt64, at: Int64 = 0, node: String = "node-a", scope: String = "scope-a"
    ) -> InboxEntry {
        InboxEntry(
            key: key, lane: LaneKey(scope: scope, node: node, lane: "chat"), seq: seq, filedAt: at,
            body: Data([1]), signer: Data(count: 16))
    }

    func testFilingTwiceFilesOnce() async throws {
        let store = try await makeStore()
        let first = try await store.file(entry("k", seq: 1))
        let second = try await store.file(entry("k", seq: 1))
        XCTAssertEqual([first, second], [true, false])
    }

    func testSettleKeepsTheMarkerAndUnfileForgetsIt() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("a", seq: 1))
        _ = try await store.file(entry("b", seq: 2))
        try await store.settle("a", at: 5)
        try await store.unfile("b")
        let a = try await store.entry("a")
        let marker = try await store.contains("a")
        let b = try await store.contains("b")
        XCTAssertNil(a)
        XCTAssertTrue(marker)
        XCTAssertFalse(b)
        let refiled = try await store.file(entry("a", seq: 1))
        XCTAssertFalse(refiled, "a settled marker still reads as a duplicate")
    }

    func testUnfileForgetsASettledKeyToo() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("a", seq: 1))
        try await store.settle("a", at: 5)
        try await store.unfile("a")
        let known = try await store.contains("a")
        XCTAssertFalse(known)
    }

    func testSettlingAnUnknownKeyChangesNothing() async throws {
        let store = try await makeStore()
        try await store.settle("ghost", at: 5)
        let known = try await store.contains("ghost")
        let filed = try await store.file(entry("ghost", seq: 1))
        let open = try await store.entry("ghost")
        XCTAssertFalse(known)
        XCTAssertTrue(filed)
        XCTAssertNotNil(open, "settling before filing must not pre-settle the key")
    }

    func testPagesFollowTheSortOrderAndNeverExceedTheLimit() async throws {
        let store = try await makeStore()
        for (key, seq, node) in [("d", 2, "node-b"), ("c", 3, "node-a"), ("b", 1, "node-a"), ("a", 1, "node-a")] {
            _ = try await store.file(entry(key, seq: UInt64(seq), node: node))
        }
        let first = try await store.unsettled(scope: "scope-a", after: nil, limit: 3)
        XCTAssertEqual(first.map(\.key), ["a", "b", "c"])
        let rest = try await store.unsettled(scope: "scope-a", after: first.last?.cursor, limit: 3)
        XCTAssertEqual(rest.map(\.key), ["d"])
        let other = try await store.unsettled(scope: "scope-b", after: nil, limit: 3)
        XCTAssertTrue(other.isEmpty)
    }

    func testUnsettledSkipsSettledEntries() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("a", seq: 1))
        _ = try await store.file(entry("b", seq: 2))
        try await store.settle("a", at: 5)
        let open = try await store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertEqual(open.map(\.key), ["b"])
    }

    func testACursorBreaksSeqTiesByKey() async throws {
        let store = try await makeStore()
        for key in ["c", "a", "b"] {
            _ = try await store.file(entry(key, seq: 7))
        }
        let first = try await store.unsettled(scope: "scope-a", after: nil, limit: 1)
        let second = try await store.unsettled(scope: "scope-a", after: first.last?.cursor, limit: 1)
        let third = try await store.unsettled(scope: "scope-a", after: second.last?.cursor, limit: 1)
        let none = try await store.unsettled(scope: "scope-a", after: third.last?.cursor, limit: 1)
        XCTAssertEqual((first + second + third).map(\.key), ["a", "b", "c"])
        XCTAssertTrue(none.isEmpty)
    }

    func testALimitOfZeroOrLessReturnsNothing() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("a", seq: 1))
        let zero = try await store.unsettled(scope: "scope-a", after: nil, limit: 0)
        let negative = try await store.unsettled(scope: "scope-a", after: nil, limit: -3)
        XCTAssertTrue(zero.isEmpty)
        XCTAssertTrue(negative.isEmpty)
    }

    func testLaneFloorsAreScopedByScope() async throws {
        let store = try await makeStore()
        let other = LaneKey(scope: "scope-b", node: "node-a", lane: "chat")
        try await store.setLaneFloor(lane, floor: 4, skipped: [], at: 1)
        let here = try await store.laneFloor(lane)
        let there = try await store.laneFloor(other)
        XCTAssertEqual(here, 4)
        XCTAssertEqual(there, 0)
    }

    func testFloorsNeverMoveBackAndSkipsAreKept() async throws {
        let store = try await makeStore()
        try await store.setLaneFloor(lane, floor: 5, skipped: [TMSeqRange(from: 2, to: 3)], at: 10)
        try await store.setLaneFloor(lane, floor: 2, skipped: [], at: 20)
        let floor = try await store.laneFloor(lane)
        let skipped = try await store.skipped(lane)
        XCTAssertEqual(floor, 5)
        XCTAssertEqual(skipped, [TMSeqRange(from: 2, to: 3)])
    }

    func testAFloorStampNeverMovesBack() async throws {
        let store = try await makeStore()
        try await store.setLaneFloor(lane, floor: 5, skipped: [], at: 100)
        try await store.setLaneFloor(lane, floor: 6, skipped: [], at: 10)
        try await store.prune(before: 50)
        let floor = try await store.laneFloor(lane)
        XCTAssertEqual(floor, 6, "the later stamp (100) decides, so the floor survives a cutoff of 50")
    }

    func testOverlappingAndRepeatedSkipRangesMerge() async throws {
        let store = try await makeStore()
        try await store.setLaneFloor(lane, floor: 9, skipped: [TMSeqRange(from: 2, to: 4), TMSeqRange(from: 2, to: 4)], at: 1)
        try await store.setLaneFloor(
            lane, floor: 9, skipped: [TMSeqRange(from: 4, to: 6), TMSeqRange(from: 7, to: 7), TMSeqRange(from: 9, to: 9)],
            at: 2)
        let skipped = try await store.skipped(lane)
        XCTAssertEqual(skipped, [TMSeqRange(from: 2, to: 7), TMSeqRange(from: 9, to: 9)])
    }

    func testPruneKeepsBodiesAndForgetsOldMarkersAndFloors() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("old", seq: 1, at: 10, node: "node-b"))
        _ = try await store.file(entry("waiting", seq: 2, at: 10, node: "node-b"))
        _ = try await store.file(entry("new", seq: 3, at: 100, node: "node-b"))
        try await store.settle("old", at: 10)
        try await store.settle("new", at: 100)
        let other = LaneKey(scope: "scope-a", node: "node-c", lane: "chat")
        try await store.setLaneFloor(other, floor: 3, skipped: [TMSeqRange(from: 1, to: 1)], at: 10)
        try await store.prune(before: 50)
        let old = try await store.contains("old")
        let waiting = try await store.entry("waiting")
        let new = try await store.contains("new")
        let floor = try await store.laneFloor(other)
        let skipped = try await store.skipped(other)
        XCTAssertFalse(old)
        XCTAssertNotNil(waiting, "a Body that has not been handed over stays however old")
        XCTAssertTrue(new)
        XCTAssertEqual(floor, 0)
        XCTAssertTrue(skipped.isEmpty)
    }

    func testPruneAgesAMarkerFromItsSettleTimeNotItsFilingTime() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("a", seq: 1, at: 10))
        try await store.settle("a", at: 90)
        try await store.prune(before: 50)
        let kept = try await store.contains("a")
        XCTAssertTrue(kept, "filed at 10 but settled at 90")
    }

    func testPruneKeepsWhatSitsExactlyAtTheCutoff() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("edge", seq: 1))
        _ = try await store.file(entry("early", seq: 2))
        try await store.settle("edge", at: 50)
        try await store.settle("early", at: 49)
        try await store.setLaneFloor(lane, floor: 2, skipped: [], at: 50)
        try await store.prune(before: 50)
        let edge = try await store.contains("edge")
        let early = try await store.contains("early")
        let floor = try await store.laneFloor(lane)
        XCTAssertTrue(edge)
        XCTAssertFalse(early)
        XCTAssertEqual(floor, 2)
    }

    func testPruneKeepsTheFloorWhileTheLaneHasAnUnsettledEntry() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("waiting", seq: 4))
        try await store.setLaneFloor(lane, floor: 3, skipped: [TMSeqRange(from: 2, to: 2)], at: 10)
        try await store.prune(before: 50)
        let floor = try await store.laneFloor(lane)
        let skipped = try await store.skipped(lane)
        XCTAssertEqual(floor, 3)
        XCTAssertEqual(skipped, [TMSeqRange(from: 2, to: 2)])
        try await store.settle("waiting", at: 60)
        try await store.prune(before: 50)
        let after = try await store.laneFloor(lane)
        XCTAssertEqual(after, 0, "once the lane has no unsettled entry, the old stamp counts again")
    }

    func testSettlingTwiceKeepsTheFirstTime() async throws {
        let store = try await makeStore()
        _ = try await store.file(entry("a", seq: 1))
        try await store.settle("a", at: 10)
        try await store.settle("a", at: 90)
        try await store.prune(before: 50)
        let known = try await store.contains("a")
        XCTAssertFalse(known, "settled at 10, so a cutoff of 50 forgets it")
    }

    func testAnEntryComesBackWithEveryFieldAndSeqsOrderAsUnsigned() async throws {
        let store = try await makeStore()
        let big = InboxEntry(
            key: "big", lane: lane, seq: UInt64.max, filedAt: 7, body: Data(), signer: Data(repeating: 9, count: 16))
        _ = try await store.file(big)
        _ = try await store.file(entry("small", seq: 1))
        let read = try await store.entry("big")
        let order = try await store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertEqual(read, big)
        XCTAssertEqual(order.map(\.key), ["small", "big"])
    }

    func testKeysOrderByBytesNotByLocale() async throws {
        let store = try await makeStore()
        for key in ["b", "B", "a", "_", "~"] {
            _ = try await store.file(entry(key, seq: 1))
        }
        let order = try await store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertEqual(order.map(\.key), ["B", "_", "a", "b", "~"])
    }

    /// Seqs around the signed 64-bit edge and at the top of the unsigned range.
    private static let edgeSeqs: [UInt64] = [0, 1, UInt64(Int64.max), UInt64(Int64.max) + 1, UInt64.max]

    func testEdgeSeqsOrderPageAndSurviveAsFloorsAndSkips() async throws {
        let store = try await makeStore()
        for seq in Self.edgeSeqs.reversed() {
            _ = try await store.file(entry("k\(seq)", seq: seq))
        }
        let expected = Self.edgeSeqs.map { "k\($0)" }
        let all = try await store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertEqual(all.map(\.key), expected)
        for (index, seq) in Self.edgeSeqs.enumerated() {
            let after = try await store.unsettled(scope: "scope-a", after: entry("k\(seq)", seq: seq).cursor, limit: 10)
            XCTAssertEqual(after.map(\.key), Array(expected.dropFirst(index + 1)), "after seq \(seq)")
            let page = try await store.unsettled(scope: "scope-a", after: nil, limit: index + 1)
            XCTAssertEqual(page.map(\.key), Array(expected.prefix(index + 1)), "page of \(index + 1)")
            let floorLane = LaneKey(scope: "scope-a", node: "node-a", lane: "floor-\(seq)")
            try await store.setLaneFloor(floorLane, floor: seq, skipped: [], at: 1)
            let floor = try await store.laneFloor(floorLane)
            XCTAssertEqual(floor, seq)
        }
        let top = UInt64.max
        try await store.setLaneFloor(lane, floor: top, skipped: [], at: 1)
        try await store.setLaneFloor(lane, floor: 1, skipped: [], at: 2)
        let floor = try await store.laneFloor(lane)
        XCTAssertEqual(floor, top)
        let half = UInt64(Int64.max)
        try await store.setLaneFloor(
            lane, floor: top, skipped: [TMSeqRange(from: half + 1, to: top - 1), TMSeqRange(from: 0, to: 1)], at: 3)
        try await store.setLaneFloor(lane, floor: top, skipped: [TMSeqRange(from: top, to: top)], at: 4)
        let skipped = try await store.skipped(lane)
        XCTAssertEqual(skipped, [TMSeqRange(from: 0, to: 1), TMSeqRange(from: half + 1, to: top)])
    }
}
