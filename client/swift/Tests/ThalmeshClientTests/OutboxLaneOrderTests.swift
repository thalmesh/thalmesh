import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// A lane reaches the hub in seq order: a receiver skips a seq it has waited for long enough, and drops it after.
final class OutboxLaneOrderTests: XCTestCase {
    private func seqs(_ f: SenderFixture, _ transport: FakeTransport) async throws -> [UInt64] {
        try await transport.published.map { try f.open($0.payload).body.seq }
    }

    func testANewLineSendsTheRefusedOneAheadOfItFirst() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let outbox = f.outbox(store: InMemoryOutboxStore(), transport: transport)
        await transport.setFailing(true)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0)
        await transport.setFailing(false)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0 + 1)
        let published = try await seqs(f, transport)
        XCTAssertEqual(published, [1, 2])
    }

    func testAOnceLineDoesNotPassAnUnsentOne() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let outbox = f.outbox(store: InMemoryOutboxStore(), transport: transport)
        await transport.setFailing(true)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0)
        await transport.setFailing(false)
        var once = f.body(lane: "chat")
        once.once = true
        try await outbox.send(once, to: "node-b", now: t0 + 1)
        let published = try await seqs(f, transport)
        XCTAssertEqual(published, [1, 2])
    }

    func testAResendPassBringsTheWaitingLinesAfterTheRefusedOne() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        await transport.setFailing(true)
        let first = try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0 + 1)
        await transport.setFailing(false)
        // Only the first line is due: the second has to follow it, not wait for its own time.
        _ = await store.markSent(
            scope: "scope-a", envelopeID: first, lastSent: t0, schedule: .restart(1), attemptsDelta: 0)
        try await outbox.resendDue(now: t0 + 2)
        let published = try await seqs(f, transport)
        XCTAssertEqual(published, [1, 2])
    }

    func testAKickStopsALaneAtTheLineThatFailsAndTheOrderSurvivesAReopen() async throws {
        let f = try SenderFixture()
        let url = try makeTempDirectory().appendingPathComponent("outbox.sqlite")
        let first = try SQLiteOutboxStore(url: url)
        let transport = FakeTransport()
        await transport.setFailing(true)
        let outbox = f.outbox(store: first, transport: transport)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0 + 1)
        try await outbox.kickAll(now: t0 + 2)
        let attempts = await transport.count("publish")
        XCTAssertEqual(attempts, 3, "the second line was never tried")
        await first.close()

        await transport.setFailing(false)
        let second = f.outbox(store: try SQLiteOutboxStore(url: url), transport: transport)
        try await second.kickUnpublished(now: t0 + 3)
        let published = try await seqs(f, transport)
        XCTAssertEqual(published, [1, 2])
    }
}
