import Foundation
import XCTest

@testable import ThalmeshClient

/// A send repeated with its idempotency key, as after a kill, is the first send again.
final class OutboxIdempotencyTests: XCTestCase {
    private static let week: Int64 = 7 * 24 * 60 * 60 * 1000

    func testTheSameKeyFilesNothingNewAlsoAfterTheAck() async throws {
        let f = try SenderFixture()
        let url = try makeTempDirectory().appendingPathComponent("outbox.sqlite")
        let transport = FakeTransport()
        let first = try SQLiteOutboxStore(url: url)
        let id = try await f.outbox(store: first, transport: transport)
            .send(f.body(), to: "node-b", now: t0, idempotencyKey: "line-1")
        _ = try await first.remove(scope: "scope-a", envelopeID: id)  // acked
        await first.close()

        let store = try SQLiteOutboxStore(url: url)
        let again = try await f.outbox(store: store, transport: transport)
            .send(f.body(), to: "node-b", now: t0 + Self.week - 1, idempotencyKey: "line-1")

        XCTAssertEqual(again, id)
        let entries = try await store.entries(scope: "scope-a")
        XCTAssertEqual(entries.count, 0)
        let publishes = await transport.count("publish")
        XCTAssertEqual(publishes, 1)
    }

    func testTwoSendsAtOnceWithOneKeyFileOneMessage() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        let body = f.body()
        async let one = outbox.send(body, to: "node-b", now: t0, idempotencyKey: "line-1")
        async let two = outbox.send(body, to: "node-b", now: t0, idempotencyKey: "line-1")
        let ids = try await [one, two]

        XCTAssertEqual(ids[0], ids[1])
        let entries = await store.entries(scope: "scope-a")
        XCTAssertEqual(entries.count, 1)
    }

    func testAnotherKeyNoKeyOrAKeyOlderThanAWeekFilesAgain() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        var ids: Set<Data> = []
        for (key, now) in [("a", t0), ("b", t0), ("a", t0 + Self.week + 1), ("", t0), ("", t0)] {
            ids.insert(try await outbox.send(f.body(), to: "node-b", now: now, idempotencyKey: key))
        }
        ids.insert(try await outbox.send(f.body(), to: "node-b", now: t0))
        XCTAssertEqual(ids.count, 6)
    }
}
