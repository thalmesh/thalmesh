import Foundation
import XCTest

@testable import ThalmeshClient

/// A clock set back must not stop resends and acks for as long as it was set back.
final class ClockSetBackTests: XCTestCase {
    private let hour: Int64 = 3_600_000

    func testAnUnackedEntryIsResentAfterTheClockWentBack() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let outbox = f.outbox(transport: transport)
        try await outbox.send(f.body(), to: "node-b", now: t0)
        try await outbox.resendDue(now: t0 - hour)
        let published = await transport.published.count
        XCTAssertEqual(published, 2)
    }

    func testAWaitingAckGoesOutAfterTheClockWentBack() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let sealer = EnvelopeSealer(node: "node-b", signer: f.fixture.peer("node-b").signer)
        let batcher = AckBatcher(sealer: sealer, roster: f.roster, transport: transport)
        await batcher.add(AckTarget(node: "node-a", envelopeID: Data(repeating: 1, count: 16)), now: t0)
        await batcher.flushDue(now: t0 - hour)
        let published = await transport.published.count
        XCTAssertEqual(published, 1)
    }
}
