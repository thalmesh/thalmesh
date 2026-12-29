import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient

/// Ordered lanes: waiting for gaps, expiry, the floor, and the bounds on what a sender may hold.
final class ReceiverLaneTests: XCTestCase {
    private let lane = LaneKey(scope: "scope-a", node: "node-a", lane: "chat")

    func testAnOrderedLaneWaitsForTheGap() async throws {
        let h = try ReceiverHarness()
        let second = try await h.send(h.ordered(2))
        let third = try await h.send(h.ordered(3))
        XCTAssertEqual([second.result, third.result], [.held, .held])
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual(first.result, .delivered)
        XCTAssertEqual(h.sink.seqs, [1, 2, 3])
        let floor = try await h.store.laneFloor(lane)
        XCTAssertEqual(floor, 3)
    }

    func testAGapIsSkippedAfterTheWaitAndItsRangeIsRecorded() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(h.ordered(3))
        await h.receiver.tick(now: t0 + TMReceiverRules.gapWaitMs - 1)
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        await h.receiver.tick(now: t0 + TMReceiverRules.gapWaitMs)
        XCTAssertEqual(h.sink.seqs, [3])
        let skipped = await h.store.inner.skipped(lane)
        XCTAssertEqual(skipped, [TMSeqRange(from: 1, to: 2)])
        let late = try await h.send(h.ordered(1), at: t0 + 70_000)
        XCTAssertEqual(late.result, .dropped(.belowFloor))
    }

    func testBelowTheFloorIsNeverFiledSoEveryCopyIsTreatedAlike() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(h.ordered(2))
        await h.receiver.tick(now: t0 + TMReceiverRules.gapWaitMs)
        let sealed = try h.fixture.seal(h.ordered(1))
        let results = [await h.receive(sealed, at: t0 + 61_000), await h.receive(sealed, at: t0 + 62_000)]
        XCTAssertEqual(results.map(\.result), [.dropped(.belowFloor), .dropped(.belowFloor)])
        XCTAssertNil(results[0].ackTo)
        let key = FiledBody.key(scope: "scope-a", node: "node-a", envelopeID: sealed.envelopeID)
        let filed = await h.store.inner.contains(key)
        XCTAssertFalse(filed)
    }

    func testSeqZeroOnAnOrderedLaneIsRefused() async throws {
        let h = try ReceiverHarness()
        let outcome = try await h.send(h.ordered(0))
        XCTAssertEqual(outcome.result, .dropped(.noSeq))
    }

    func testAnExpiredEnvelopeIsDroppedButUsesUpItsSeq() async throws {
        let h = try ReceiverHarness()
        let old = Msg(seq: 1, sentAt: t0 - 8 * 86_400_000)
        let expired = try await h.send(old)
        XCTAssertEqual(expired.result, .dropped(.expired))
        XCTAssertNil(expired.ackTo)
        let next = try await h.send(h.ordered(2))
        XCTAssertEqual(next.result, .delivered, "the lane did not wait for the expired seq 1")
        XCTAssertEqual(h.sink.seqs, [2])
    }

    func testAnExpiredLaterSeqDoesNotMakeTheLaneDropALiveEarlierOne() async throws {
        let h = try ReceiverHarness()
        let expired = try await h.send(Msg(seq: 2, sentAt: t0 - 8 * 86_400_000))
        XCTAssertEqual(expired.result, .dropped(.expired))
        let live = try await h.send(h.ordered(1))
        XCTAssertEqual(live.result, .delivered)
        let floor = try await h.store.laneFloor(lane)
        XCTAssertEqual(floor, 2)
        XCTAssertEqual(h.sink.seqs, [1])
    }

    func testALaneLeavesMemoryOnceNothingWaitsAndItsFloorIsKept() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(h.ordered(2))
        let held = await h.receiver.laneCount
        XCTAssertEqual(held, 1)
        _ = try await h.send(h.ordered(1))
        let after = await h.receiver.laneCount
        XCTAssertEqual(after, 0)
        let again = try await h.send(h.ordered(2))
        XCTAssertEqual(again.result, .dropped(.belowFloor), "the lane came back at floor 2")
        let next = try await h.send(h.ordered(3))
        XCTAssertEqual(next.result, .delivered)
    }

    func testLanesPerSenderAreCapped() async throws {
        let h = try ReceiverHarness()
        for n in 0..<ReceiverLimits.maxLanesPerSender {
            let held = try await h.send(h.ordered(2, lane: "lane\(n)"))
            XCTAssertEqual(held.result, .held)
        }
        let refused = try await h.send(h.ordered(2, lane: "one-too-many"))
        XCTAssertEqual(refused.result, .dropped(.lanes))
        let other = try await h.send(h.ordered(2, sender: "node-c"))
        XCTAssertEqual(other.result, .held, "another sender has its own lanes")
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["lanes.full"], 1)
    }

    func testALaneHoldsAtMostMaxWaitingEnvelopesButTakesItsNextSeq() async throws {
        let h = try ReceiverHarness()
        let room = ReceiverLimits.maxWaitingPerLane
        for seq in 2..<UInt64(room + 2) {
            let held = try await h.send(h.ordered(seq))
            XCTAssertEqual(held.result, .held)
        }
        let full = try await h.send(h.ordered(UInt64(room + 2)))
        XCTAssertEqual(full.result, .dropped(.waiting))
        let next = try await h.send(h.ordered(1))
        XCTAssertEqual(next.result, .delivered)
        XCTAssertEqual(h.sink.seqs.count, room + 1)
    }

    func testASenderOverItsQuotaIsRefusedAndNotFiled() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 1_000_000, count: 3, restorePage: 64))
        for seq in 2...4 {
            let held = try await h.send(h.ordered(UInt64(seq)))
            XCTAssertEqual(held.result, .held, "holding exactly the quota is allowed")
        }
        let sealed = try h.fixture.seal(h.ordered(5))
        let refused = await h.receive(sealed)
        XCTAssertEqual(refused.result, .dropped(.quota))
        XCTAssertNil(refused.ackTo)
        let key = FiledBody.key(scope: "scope-a", node: "node-a", envelopeID: sealed.envelopeID)
        let filed = await h.store.inner.contains(key)
        XCTAssertFalse(filed)
        let other = try await h.send(h.ordered(2, sender: "node-c"))
        XCTAssertEqual(other.result, .held, "another sender is unaffected")
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["quota.full"], 1)
    }

    func testTheNextSeqIsExemptAndReleasingGivesTheQuotaBack() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 1_000_000, count: 3, restorePage: 64))
        for seq in 2...4 {
            _ = try await h.send(h.ordered(UInt64(seq)))
        }
        let exempt = try await h.send(h.ordered(1))
        XCTAssertEqual(exempt.result, .delivered, "seq floor + 1 frees what waits, so it is never refused")
        XCTAssertEqual(h.sink.seqs, [1, 2, 3, 4])
        for seq in 6...8 {
            let held = try await h.send(h.ordered(UInt64(seq)))
            XCTAssertEqual(held.result, .held)
        }
    }

    func testTheByteQuotaRefusesToo() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 2_500, count: 100, restorePage: 64))
        let results = [
            try await h.send(h.ordered(2, size: 1000)),
            try await h.send(h.ordered(3, size: 1000)),
            try await h.send(h.ordered(4, size: 1000)),
        ]
        XCTAssertEqual(results.map(\.result), [.held, .held, .dropped(.quota)])
    }

    func testAQuotaOfZeroIsRaisedToOne() {
        let quota = ReceiverQuota(bytes: 0, count: -5, restorePage: 0)
        XCTAssertEqual(quota, ReceiverQuota(bytes: 1, count: 1, restorePage: 1))
    }

    func testARestoreWithAPageOfZeroStillRestoresEverything() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 1_000_000, count: 3, restorePage: 0))
        for _ in 0..<3 {
            try await h.file(Msg(unordered: true))
        }
        await h.receiver.restore(now: t0)
        XCTAssertEqual(h.sink.deliveries.count, 3)
    }
}
