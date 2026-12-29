import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient

/// Races across suspensions: the test store holds one `file` call at its gate while other receives go on.
final class ReceiverRaceTests: XCTestCase {
    private let lane = LaneKey(scope: "scope-a", node: "node-a", lane: "chat")

    /// Starts `sealed` and returns once its `file` call is waiting at the gate.
    private func receiveAtTheGate(_ h: ReceiverHarness, _ sealed: Sealed) async -> Task<ReceiveOutcome, Never> {
        await h.store.armGate()
        let task = Task { await h.receive(sealed) }
        await h.store.waitForArrivals(1)
        return task
    }

    func testARestoreDeliversAReleasedBodyWhenItsSenderHasEveryLaneWaiting() async throws {
        let h = try ReceiverHarness()
        for n in 0..<ReceiverLimits.maxLanesPerSender {
            try await h.file(h.ordered(2, lane: "lane\(n)"))
        }
        try await h.file(h.ordered(1, lane: "released"), floor: 1)
        await h.receiver.restore(now: t0)
        XCTAssertEqual(h.sink.deliveries.map(\.body.lane), ["released"], "replay ignores the lane cap")
        let lanes = await h.receiver.laneCount
        XCTAssertEqual(lanes, ReceiverLimits.maxLanesPerSender)
    }

    func testAHeldSeqIsNotLostWhenTheFirstReceiveRestores() async throws {
        let h = try ReceiverHarness()
        let second = try h.fixture.seal(h.ordered(2))
        _ = await h.receive(second)
        _ = try h.restart()
        let resent = await h.receive(second)
        XCTAssertEqual(resent.result, .duplicate, "restored first, so the resend is a copy and is acked again")
        XCTAssertNotNil(resent.ackTo)
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual(first.result, .delivered)
        XCTAssertEqual(h.sink.seqs, [1, 2])
    }

    func testALaneEvictedWhileFilingComesBackAtItsNewFloor() async throws {
        let h = try ReceiverHarness()
        let third = try h.fixture.seal(h.ordered(3))
        let slow = await receiveAtTheGate(h, third)
        for seq: UInt64 in [1, 2] {
            let outcome = try await h.send(h.ordered(seq))
            XCTAssertEqual(outcome.result, .delivered)
        }
        let evicted = await h.receiver.laneCount
        XCTAssertEqual(evicted, 0, "nothing waits, so the lane left memory while seq 3 is still filing")
        await h.store.openGate()
        let outcome = await slow.value
        XCTAssertEqual(outcome.result, .delivered)
        XCTAssertEqual(h.sink.seqs, [1, 2, 3])
        let skipped = await h.store.inner.skipped(lane)
        XCTAssertTrue(skipped.isEmpty, "nothing was skipped")
    }

    func testAnEnvelopeRefusedAfterARaceIsUnfiledSoItsResendIsNotAcked() async throws {
        let h = try ReceiverHarness()
        let loser = try h.fixture.seal(h.ordered(2))
        let slow = await receiveAtTheGate(h, loser)
        let winner = try await h.send(h.ordered(2))
        XCTAssertEqual(winner.result, .held)
        await h.store.openGate()
        let outcome = await slow.value
        XCTAssertEqual(outcome.result, .dropped(.duplicate))
        XCTAssertNil(outcome.ackTo)
        let key = FiledBody.key(scope: "scope-a", node: "node-a", envelopeID: loser.envelopeID)
        let filed = await h.store.inner.contains(key)
        XCTAssertFalse(filed)
        let resent = await h.receive(loser)
        XCTAssertEqual(resent.result, .dropped(.duplicate))
        XCTAssertNil(resent.ackTo)
    }

    func testTheLaneCapHoldsWhileAReceiveIsFiling() async throws {
        let h = try ReceiverHarness()
        for n in 0..<(ReceiverLimits.maxLanesPerSender - 1) {
            _ = try await h.send(h.ordered(2, lane: "lane\(n)"))
        }
        let last = try h.fixture.seal(h.ordered(2, lane: "last"))
        let slow = await receiveAtTheGate(h, last)
        await h.receiver.tick(now: t0)
        let evicted = await h.receiver.laneCount
        XCTAssertEqual(evicted, ReceiverLimits.maxLanesPerSender - 1, "the idle but pinned lane left memory")
        let refused = try await h.send(h.ordered(2, lane: "one-too-many"))
        XCTAssertEqual(refused.result, .dropped(.lanes), "the pinned lane still counts against the cap")
        await h.store.openGate()
        let outcome = await slow.value
        XCTAssertEqual(outcome.result, .held)
        let count = await h.receiver.laneCount
        XCTAssertEqual(count, ReceiverLimits.maxLanesPerSender)
    }

    func testTheQuotaHoldsWhileAReceiveIsFiling() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 1_000_000, count: 2, restorePage: 64))
        _ = try await h.send(h.ordered(2))
        let slow = await receiveAtTheGate(h, try h.fixture.seal(h.ordered(3)))
        let refused = try await h.send(h.ordered(4))
        XCTAssertEqual(refused.result, .dropped(.quota), "the envelope that is filing already counts")
        await h.store.openGate()
        let outcome = await slow.value
        XCTAssertEqual(outcome.result, .held)
    }

    func testACopyWhileTheFirstIsFilingIsNotAcked() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.seal(h.ordered(2))
        let slow = await receiveAtTheGate(h, sealed)
        let copy = await h.receive(sealed)
        XCTAssertEqual(copy.result, .dropped(.inflight))
        XCTAssertNil(copy.ackTo)
        await h.store.openGate()
        let first = await slow.value
        XCTAssertEqual(first.result, .held)
        let later = await h.receive(sealed)
        XCTAssertEqual(later.result, .duplicate)
    }

    func testAnUnorderedCopyWhileTheFirstIsFilingIsNotAckedEither() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.seal(Msg(unordered: true))
        let slow = await receiveAtTheGate(h, sealed)
        let copy = await h.receive(sealed)
        XCTAssertEqual(copy.result, .dropped(.inflight))
        await h.store.openGate()
        let first = await slow.value
        XCTAssertEqual(first.result, .delivered)
        XCTAssertEqual(h.sink.deliveries.count, 1)
    }

    func testTwoConcurrentRestoresShareOneRun() async throws {
        let single = try ReceiverHarness()
        try await single.file(Msg(unordered: true))
        await single.receiver.restore(now: t0)
        let oneRun = await single.store.unsettledCalls

        let h = try ReceiverHarness()
        try await h.file(Msg(unordered: true))
        async let a: Void = h.receiver.restore(now: t0)
        async let b: Void = h.receiver.restore(now: t0)
        _ = await (a, b)
        XCTAssertEqual(h.sink.deliveries.count, 1)
        let calls = await h.store.unsettledCalls
        XCTAssertEqual(calls, oneRun, "the second caller waited for the first run and read nothing itself")
    }
}
