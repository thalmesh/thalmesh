import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient

/// The gap wait counts only while the receiver is awake and hears a hub: after a pause it starts anew.
final class ReceiverGapLinkTests: XCTestCase {
    func testTheWaitDoesNotRunOutDuringASleepOrALostLink() async throws {
        let h = try ReceiverHarness()
        await h.receiver.linked(now: t0)
        _ = try await h.send(h.ordered(2))
        let back = t0 + 5 * 60_000
        await h.receiver.tick(now: back)
        XCTAssertTrue(h.sink.deliveries.isEmpty, "nothing heard since the pause")

        await h.receiver.linked(now: back)
        for step in stride(from: Int64(10_000), to: TMReceiverRules.gapWaitMs, by: 10_000) {
            await h.receiver.linked(now: back + step)
            await h.receiver.tick(now: back + step)
        }
        XCTAssertTrue(h.sink.deliveries.isEmpty, "the wait started anew")
        await h.receiver.linked(now: back + TMReceiverRules.gapWaitMs)
        await h.receiver.tick(now: back + TMReceiverRules.gapWaitMs)
        XCTAssertEqual(h.sink.seqs, [2])
    }
}
