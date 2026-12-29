import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

final class OutboxTests: XCTestCase {
    func testSendSealsFilesAndPublishes() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        let published = await transport.published
        XCTAssertEqual(published.count, 1)
        XCTAssertEqual(published[0].msgID, id.map { String(format: "%02x", $0) }.joined())
        let opened = try f.open(published[0].payload)
        XCTAssertEqual(opened.body.envelopeID, id)
        XCTAssertEqual(opened.body.seq, 1)
        let entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.payload, published[0].payload)
        XCTAssertEqual(entry?.attempts, 1)
        XCTAssertEqual(entry?.lastSent, t0)
        XCTAssertEqual(entry?.interval, Outbox.firstInterval)
        let counts = await outbox.counts
        XCTAssertEqual(counts["published"], 1)
    }

    func testSeqIsPerLaneAndOnlyOrderedLanesGetOne() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let outbox = f.outbox(transport: transport)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0)
        try await outbox.send(f.body(lane: "chat"), to: "node-b", now: t0)
        try await outbox.send(f.body(lane: "other"), to: "node-b", now: t0)
        try await outbox.send(f.body(lane: "chat", unordered: true), to: "node-b", now: t0)
        let seqs = try await transport.published.map { try f.open($0.payload).body.seq }
        XCTAssertEqual(seqs, [1, 2, 1, 0])
    }

    func testARefusedBodyFilesNothingAndTakesNoSeq() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        var stamped = f.body()
        stamped.seq = 5
        let refused = [
            (stamped, "node-b"), (f.body(lane: ""), "node-b"), (f.body(kind: "no way"), "node-b"),
            (f.body(), "node-x"),
        ]
        for (body, node) in refused {
            do {
                try await outbox.send(body, to: node, now: t0)
                XCTFail("sent")
            } catch is SendError {}
        }
        let entries = await store.entries(scope: "scope-a")
        XCTAssertEqual(entries.count, 0)
        let published = await transport.published
        XCTAssertEqual(published.count, 0)
        try await outbox.send(f.body(), to: "node-b", now: t0)
        let first = try await transport.published.map { try f.open($0.payload).body.seq }
        XCTAssertEqual(first, [1])
    }

    func testARevokedNodeAndANodeWithoutAnEpochKeyAreRefused() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        await outbox.setRoster(try f.fixture.roster(revoked: ["node-b"], publishing: ["node-a"]))
        for node in ["node-b", "node-c"] {
            do {
                try await outbox.send(f.body(), to: node, now: t0)
                XCTFail("sent to \(node)")
            } catch let error as SendError {
                XCTAssertEqual(error, node == "node-b" ? .unknownNode(node) : .noEpochKey(node))
            }
        }
        let entries = await store.entries(scope: "scope-a")
        XCTAssertEqual(entries.count, 0)
    }

    func testAFailedPublishStaysFiled() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        await transport.setFailing(true)
        let outbox = f.outbox(store: store, transport: transport)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        let entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.attempts, 0)
        XCTAssertEqual(entry?.lastSent, t0)
        XCTAssertEqual(entry?.interval, Outbox.firstInterval)
        let counts = await outbox.counts
        XCTAssertEqual(counts["publish.failed"], 1)
        XCTAssertNil(counts["published"])
    }

    func testOnceExpiresInTenMinutesAndANearerExpiryWins() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        let open = try await outbox.send(f.body(once: true), to: "node-b", now: t0)
        let far = try await outbox.send(f.body(once: true, expiresAt: t0 + 3_600_000), to: "node-b", now: t0)
        let near = try await outbox.send(f.body(once: true, expiresAt: t0 + 1000), to: "node-b", now: t0)
        for (id, deadline) in [(open, t0 + 600_000), (far, t0 + 600_000), (near, t0 + 1000)] {
            let entry = await store.entry(scope: "scope-a", envelopeID: id)
            XCTAssertEqual(entry?.deadline, deadline)
            XCTAssertEqual(entry?.once, true)
        }
    }
}
