import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// Two clients of one scope on a real nats-server: an envelope goes from `node-a` to `node-b` and its ack back.
final class ScopeClientLoopbackTests: TransportTestCase {
    private struct Device {
        let client: ScopeClient
        let outbox: Outbox
        let transport: AckCountingTransport
        let sink: RecordingSink
    }

    private func device(
        _ id: String, fixture: Fixture, roster: Roster, hub: LoopbackHub, user: HubUser, clock: ManualClock
    ) throws -> Device {
        let peer = fixture.peer(id)
        let settings = ScopeConfig(
            scope: "scope-a", mailbox: peer.mailbox, hubs: HubList(urls: [hub.url]), credential: .nkeySeed(user.seed),
            createConsumerIfMissing: true, fetchExpires: 0.3, connectTimeout: 3)
        let transport = AckCountingTransport(try transport(settings))
        let sealer = EnvelopeSealer(node: id, signer: peer.signer)
        let outbox = Outbox(sealer: sealer, roster: roster, store: InMemoryOutboxStore(), transport: transport)
        let sink = RecordingSink()
        let receiver = Receiver(
            mailbox: peer.mailbox, roster: roster, keys: OneKey(key: peer.epoch), store: InMemoryInboxStore(),
            sink: sink, ackSink: outbox)
        let client = ScopeClient(
            transport: transport, receiver: receiver, outbox: outbox,
            batcher: AckBatcher(sealer: sealer, roster: roster, transport: transport),
            clock: { clock.now() })
        return Device(client: client, outbox: outbox, transport: transport, sink: sink)
    }

    func testAnEnvelopeAndItsAckTravelBetweenTwoClients() async throws {
        let fixture = Fixture()
        let roster = try fixture.roster(publishing: ["node-a"])
        let users = try (0..<2).map { _ in try HubUser.make() }
        let hub = try await startedHub(users: users)
        let clock = ManualClock()
        let a = try device("node-a", fixture: fixture, roster: roster, hub: hub, user: users[0], clock: clock)
        let b = try device("node-b", fixture: fixture, roster: roster, hub: hub, user: users[1], clock: clock)
        await a.client.start()
        await b.client.start()
        addTeardownBlock {
            await a.client.stop()
            await b.client.stop()
        }

        let linked = await eventually { await a.transport.connectedHub != nil }
        XCTAssertTrue(linked)
        try await a.client.send(
            TMBody.with {
                $0.kind = TMKinds.tabSay
                $0.lane = "chat"
                $0.payload = Data(count: 10)
            }, to: "node-b")
        let delivered = await eventually(10) { b.sink.deliveries.count == 1 }
        XCTAssertTrue(delivered)
        XCTAssertEqual(b.sink.deliveries.first?.signerNode, "node-a")

        let acked = await eventually(10) {
            clock.advance(AckBatcher.maxDelay)
            return await a.outbox.counts["acked"] == 1
        }
        XCTAssertTrue(acked, "the ack did not reach node-a")
        let pending = try await a.outbox.store.entries(scope: "scope-a")
        XCTAssertTrue(pending.isEmpty, "the sender still holds the entry")
        let hubAcked = await eventually { b.transport.ackCount == 1 }
        XCTAssertTrue(hubAcked, "the hub message of node-b was not acked")
    }
}
