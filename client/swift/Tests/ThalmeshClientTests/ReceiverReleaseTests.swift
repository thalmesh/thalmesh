import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient

/// The hand-over re-checks, restoring after a restart, tick and prune.
final class ReceiverReleaseTests: XCTestCase {
    private let lane = LaneKey(scope: "scope-a", node: "node-a", lane: "chat")

    func testAHeldBodyIsFiledWithItsLaneAndSeqBeforeTheAck() async throws {
        let h = try ReceiverHarness()
        let held = try await h.send(h.ordered(2))
        XCTAssertEqual(held.result, .held)
        let entries = try await h.store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertEqual(entries.map(\.seq), [2])
        XCTAssertEqual(entries.map(\.lane), [lane])
    }

    func testABodyIsSettledAfterTheHandOverAndItsMarkerStays() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.seal(h.ordered(1))
        _ = await h.receive(sealed)
        let unsettled = try await h.store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertTrue(unsettled.isEmpty)
        let again = await h.receive(sealed, at: t0 + 1000)
        XCTAssertEqual(again.result, .dropped(.belowFloor), "below the floor, and still not delivered twice")
        XCTAssertEqual(h.sink.seqs, [1])
    }

    func testAHeldBodyThatExpiredWhileWaitingIsNotDelivered() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(Msg(seq: 2, expiresAt: t0 + 60_000))
        await h.receiver.tick(now: t0 + 5 * 60_000)
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["released.expired"], 1)
        let unsettled = try await h.store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertTrue(unsettled.isEmpty, "settled all the same")
    }

    func testAHeldBodyOfASignerRevokedMeanwhileIsNotDelivered() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(h.ordered(2))
        _ = try await h.send(h.ordered(2, sender: "node-c"))
        await h.receiver.setRoster(try h.fixture.roster(revoked: ["node-a"]))
        await h.receiver.tick(now: t0 + TMReceiverRules.gapWaitMs)
        XCTAssertEqual(h.sink.deliveries.map(\.signerNode), ["node-c"])
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["released.revoked"], 1)
        let refused = try await h.send(h.ordered(3), at: t0 + 70_000)
        guard case .dropped(.open(let error)) = refused.result else {
            return XCTFail("\(refused.result)")
        }
        XCTAssertEqual(error.rule, 4)
    }

    func testHeldBodiesAreReplayedInLaneOrderAfterARestart() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(h.ordered(2))
        _ = try await h.send(h.ordered(3))
        let restarted = try h.restart()
        await restarted.restore(now: t0)
        let isRestored = await restarted.isRestored
        XCTAssertTrue(isRestored)
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual(first.result, .delivered)
        XCTAssertEqual(h.sink.seqs, [1, 2, 3])
    }

    func testAReleasedButUndeliveredBodyIsDeliveredOnRestore() async throws {
        let h = try ReceiverHarness()
        try await h.file(h.ordered(1), floor: 1)
        let restarted = try h.restart()
        await restarted.restore(now: t0)
        XCTAssertEqual(h.sink.seqs, [1])
        await restarted.restore(now: t0)
        XCTAssertEqual(h.sink.seqs, [1], "a second restore finds nothing")
    }

    func testRestoreOfMoreThanAPageDeliversAllInBoundedPages() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 1_000_000, count: 3, restorePage: 4))
        for _ in 0..<10 {
            try await h.file(Msg(unordered: true))
        }
        await h.receiver.restore(now: t0)
        XCTAssertEqual(h.sink.deliveries.count, 10)
        let calls = await h.store.unsettledCalls
        XCTAssertEqual(calls, 4, "pages of 4, 4 and 2, then an empty one")
    }

    func testHeldBodiesBeyondTheQuotaWaitByKeyAndAllComeOut() async throws {
        let h = try ReceiverHarness(quota: ReceiverQuota(bytes: 1_000_000, count: 3, restorePage: 4))
        for seq in 2...11 {
            try await h.file(h.ordered(UInt64(seq)))
        }
        await h.receiver.restore(now: t0)
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual(first.result, .delivered)
        XCTAssertEqual(h.sink.seqs, Array(1...11))
    }

    func testAFailedRestoreDropsReceivesAndResumes() async throws {
        let h = try ReceiverHarness()
        await h.store.set(unsettledFailures: 1)
        let failed = try await h.send(Msg(unordered: true))
        XCTAssertEqual(failed.result, .dropped(.restore))
        XCTAssertNil(failed.ackTo)
        let notYet = await h.receiver.isRestored
        XCTAssertFalse(notYet)
        let resumed = try await h.send(Msg(unordered: true))
        XCTAssertEqual(resumed.result, .delivered)
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["restore.failed"], 1)
    }

    func testAFirstReceiveRestoresWithoutBeingTold() async throws {
        let h = try ReceiverHarness()
        try await h.file(Msg(unordered: true))
        _ = try await h.send(Msg(unordered: true))
        XCTAssertEqual(h.sink.deliveries.count, 2)
    }

    func testALoadThatFailsLeavesTheBodyForTheNextRestart() async throws {
        let h = try ReceiverHarness()
        _ = try await h.send(h.ordered(2))
        await h.store.set(failEntries: true)
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual(first.result, .delivered, "filed durably, so it is acked")
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["load.failed"], 2)
        await h.store.set(failEntries: false)
        let restarted = try h.restart()
        await restarted.restore(now: t0)
        XCTAssertEqual(h.sink.seqs, [1, 2])
    }

    func testAFailedDeliveryIsHandedOverAgainAfterARestart() async throws {
        let h = try ReceiverHarness()
        h.sink.fail(next: 1)
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual(first.result, .delivered, "filed durably, so it is acked")
        _ = try await h.send(h.ordered(2))
        XCTAssertEqual(h.sink.seqs, [2], "the lane is not held")
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["deliver.failed"], 1)
        let restarted = try h.restart()
        await restarted.restore(now: t0)
        XCTAssertEqual(h.sink.seqs, [2, 1])
    }

    func testALoadOfAMissingBodyIsCounted() async throws {
        let h = try ReceiverHarness()
        let held = try h.fixture.seal(h.ordered(2))
        _ = await h.receive(held)
        await h.store.inner.unfile(FiledBody.key(scope: "scope-a", node: "node-a", envelopeID: held.envelopeID))
        _ = try await h.send(h.ordered(1))
        XCTAssertEqual(h.sink.seqs, [1])
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["load.missing"], 1)
    }

    func testTickPrunesTheSeenWindowAtMostHourly() async throws {
        let h = try ReceiverHarness()
        await h.receiver.tick(now: t0)
        await h.receiver.tick(now: t0 + ReceiverLimits.pruneIntervalMs - 1)
        var cutoffs = await h.store.pruneCutoffs
        XCTAssertEqual(cutoffs, [t0 - TMReceiverRules.seenWindowMs])
        await h.receiver.tick(now: t0 + ReceiverLimits.pruneIntervalMs)
        cutoffs = await h.store.pruneCutoffs
        XCTAssertEqual(cutoffs.count, 2)
    }

    func testThePruneWindowOutlastsTheLongestEnvelopeLifetimePlusSkew() {
        XCTAssertGreaterThan(
            TMReceiverRules.seenWindowMs, TMReceiverRules.defaultLifetimeMs + TMReceiverRules.skewMs)
    }

    func testAReleasedEntryIsSettledAtTheTimeItsStepWasQueued() async throws {
        let h = try ReceiverHarness()
        let held = try h.fixture.seal(h.ordered(2))
        _ = await h.receive(held, at: t0)
        _ = try await h.send(h.ordered(1), at: t0 + 5_000)
        let key = FiledBody.key(scope: "scope-a", node: "node-a", envelopeID: held.envelopeID)
        let times = await h.store.settleTimes
        XCTAssertEqual(times[key], t0 + 5_000)
    }

    func testAFailedFloorWriteIsCountedAndItsMemoGoesOnceTheLaneIsIdle() async throws {
        let h = try ReceiverHarness()
        await h.store.set(failFloorWrites: true)
        let outcome = try await h.send(h.ordered(1))
        XCTAssertEqual(outcome.result, .delivered)
        await h.receiver.tick(now: t0 + 1_000)
        let memos = await h.receiver.floorMemos
        XCTAssertTrue(memos.isEmpty, "idle and unpinned, so a memo that never reached the store is not kept")
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["store.failed"], 1)
        let lane = LaneKey(scope: "scope-a", node: "node-a", lane: "chat")
        let stored = await h.store.inner.laneFloor(lane)
        XCTAssertEqual(stored, 0)
    }
}
