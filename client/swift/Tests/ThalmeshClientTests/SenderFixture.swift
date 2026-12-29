import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

@testable import ThalmeshClient

/// `node-a` sending to `node-b` in the receiver tests' scope. `node-a` publishes an epoch key too, so
/// `node-b` can send acks back.
final class SenderFixture {
    let fixture = Fixture()
    let roster: Roster
    let sealer: EnvelopeSealer

    init() throws {
        roster = try fixture.roster(publishing: ["node-a"])
        sealer = EnvelopeSealer(node: "node-a", signer: fixture.peer("node-a").signer)
    }

    /// A body a caller would hand to `send`.
    func body(
        lane: String = "chat", kind: String = TMKinds.tabSay, unordered: Bool = false, once: Bool = false,
        expiresAt: Int64 = 0
    ) -> TMBody {
        TMBody.with {
            $0.kind = kind
            $0.lane = lane
            $0.unordered = unordered
            $0.once = once
            $0.expiresAtUnixMs = expiresAt
            $0.payload = Data(count: 10)
        }
    }

    /// What `node-b` makes of an envelope.
    func open(_ payload: Data) throws -> Opened {
        try Opener.open(try TMEnvelope(serializedBytes: payload), keys: fixture.keys, roster: roster)
    }

    func outbox(
        store: any OutboxStore = InMemoryOutboxStore(), transport: FakeTransport
    ) -> Outbox {
        Outbox(sealer: sealer, roster: roster, store: store, transport: transport)
    }
}
