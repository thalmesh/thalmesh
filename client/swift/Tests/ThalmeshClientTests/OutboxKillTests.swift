import Foundation
import XCTest

@testable import ThalmeshClient

/// A kill between two store calls, simulated by a store that stops writing. The in-memory store cannot
/// survive a real kill, so these test the order and the number of writes the outbox makes, which is what a
/// durable store relies on.
final class OutboxKillTests: XCTestCase {
    private let minute: Int64 = 60_000

    func testAnAckFromTheWrongNodeWritesNothing() async throws {
        let f = try SenderFixture()
        let store = DyingOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        let before = await store.writes
        await outbox.acked([id], by: "node-c", scope: "scope-a")
        let after = await store.writes
        XCTAssertEqual(after, before)
    }

    func testAResendNeedsOneWrite() async throws {
        let f = try SenderFixture()
        let store = DyingOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        try await outbox.send(f.body(), to: "node-b", now: t0)
        let before = await store.writes
        try await outbox.resendDue(now: t0 + 10 * minute)
        let after = await store.writes
        XCTAssertEqual(after - before, 1)
    }

    func testAResendKilledBeforeItsWriteKeepsTheEntryForTheNextLife() async throws {
        let f = try SenderFixture()
        let store = DyingOutboxStore()
        let first = FakeTransport()
        let outbox = f.outbox(store: store, transport: first)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        await store.allowWrites(0)
        do {
            try await outbox.resendDue(now: t0 + 10 * minute)
            XCTFail("the store was dead")
        } catch is StoreFailure {}
        let kept = await store.inner.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(kept?.attempts, 1)
        // The app restarts on the same store: the entry is still due and goes out again, with the same id.
        let second = FakeTransport()
        let restarted = f.outbox(store: store.inner, transport: second)
        try await restarted.resendDue(now: t0 + 10 * minute)
        let resent = await second.published
        let original = await first.published
        XCTAssertEqual(resent.count, 1)
        XCTAssertEqual(resent.first?.msgID, original.first?.msgID)
        XCTAssertEqual(resent.first?.payload, original.first?.payload)
    }

    func testAnAckIsNotLostWhenTheStoreFails() async throws {
        let f = try SenderFixture()
        let store = DyingOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        await store.allowWrites(0)
        await outbox.acked([id], by: "node-b", scope: "scope-a")
        let kept = await store.inner.entry(scope: "scope-a", envelopeID: id)
        let counts = await outbox.counts
        XCTAssertNotNil(kept)
        XCTAssertEqual(counts["store.failed"], 1)
    }
}
