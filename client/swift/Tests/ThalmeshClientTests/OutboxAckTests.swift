import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

final class OutboxAckTests: XCTestCase {
    func testOnlyTheDestinationNodeSettlesAnEntry() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.acked([id], by: "node-c", scope: "scope-a")
        var entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertNotNil(entry)
        await outbox.acked([id], by: "node-b", scope: "scope-a")
        entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertNil(entry)
        let counts = await outbox.counts
        XCTAssertEqual(counts["ack.wrong_node"], 1)
        XCTAssertEqual(counts["acked"], 1)
    }

    func testAnUnknownIdAndAnotherScopeAreIgnored() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.acked([Data(count: 16)], by: "node-b", scope: "scope-a")
        await outbox.acked([id], by: "node-b", scope: "scope-z")
        let entries = await store.entries(scope: "scope-a")
        let counts = await outbox.counts
        XCTAssertEqual(entries.count, 1)
        XCTAssertEqual(counts.filter { $0.key.hasPrefix("ack") }.count, 0)
    }

    func testAnEntryAckedWhileItIsBeingPublishedStaysGone() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        await transport.setHook {
            let ids = await store.entries(scope: "scope-a").map(\.envelopeID)
            await outbox.acked(ids, by: "node-b", scope: "scope-a")
        }
        // The hook runs inside the publish of the send, after the entry was filed and before it is updated.
        try await outbox.send(f.body(), to: "node-b", now: t0)
        let entries = await store.entries(scope: "scope-a")
        XCTAssertEqual(entries.count, 0)
    }

    func testTheReceiverPassesAnAckOnToTheOutbox() async throws {
        let f = try SenderFixture()
        // node-b acks to node-a; node-a's receiver feeds the ack to its outbox.
        let store = InMemoryOutboxStore()
        let outbox = Outbox(sealer: f.sealer, roster: f.roster, store: store, transport: FakeTransport())
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        let transport = FakeTransport()
        let batcher = AckBatcher(
            sealer: EnvelopeSealer(node: "node-b", signer: f.fixture.peer("node-b").signer),
            roster: f.roster, transport: transport)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id), now: t0)
        await batcher.flushAll(now: t0)
        let sentAcks = await transport.published
        let ack = try XCTUnwrap(sentAcks.first)
        let receiver = Receiver(
            mailbox: f.fixture.peer("node-a").mailbox, roster: f.roster,
            keys: OneKey(key: f.fixture.peer("node-a").epoch), store: InMemoryInboxStore(),
            sink: RecordingSink(), ackSink: outbox)
        let outcome = await receiver.receive(payload: ack.payload, subject: ack.subject, now: t0)
        XCTAssertEqual(outcome.result, .ack)
        let left = await store.entries(scope: "scope-a")
        XCTAssertEqual(left.count, 0)
    }
}
