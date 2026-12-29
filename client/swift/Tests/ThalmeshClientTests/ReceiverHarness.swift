import Foundation
import ThalmeshIdentity

@testable import ThalmeshClient

/// A receiver for `node-b` of a `Fixture` scope with recording sinks and a test store.
final class ReceiverHarness {
    let fixture = Fixture()
    let store: TestInboxStore
    let sink = RecordingSink()
    let acks = RecordingAckSink()
    let quota: ReceiverQuota
    private(set) var receiver: Receiver

    init(quota: ReceiverQuota = .standard, store: TestInboxStore = TestInboxStore()) throws {
        self.store = store
        self.quota = quota
        receiver = try Self.make(fixture, store, sink, acks, quota, roster: nil)
    }

    private static func make(
        _ fixture: Fixture, _ store: TestInboxStore, _ sink: RecordingSink, _ acks: RecordingAckSink,
        _ quota: ReceiverQuota, roster: Roster?
    ) throws -> Receiver {
        Receiver(
            mailbox: fixture.receiver.mailbox,
            roles: ["assistant"],
            roster: try roster ?? fixture.roster(),
            keys: fixture.keys,
            store: store,
            sink: sink,
            ackSink: acks,
            quota: quota)
    }

    /// A new receiver on the same store, as after a restart of the app. The sinks stay, so a test sees both lives.
    func restart() throws -> Receiver {
        receiver = try Self.make(fixture, store, sink, acks, quota, roster: nil)
        return receiver
    }

    func send(_ m: Msg, at now: Int64 = t0) async throws -> ReceiveOutcome {
        let sealed = try fixture.seal(m)
        return await receiver.receive(payload: sealed.payload, subject: sealed.subject, now: now)
    }

    func receive(_ sealed: Sealed, at now: Int64 = t0) async -> ReceiveOutcome {
        await receiver.receive(payload: sealed.payload, subject: sealed.subject, now: now)
    }

    var recipient: SealRecipient {
        let key = fixture.current.currentEpochKey("node-b")!
        return SealRecipient(epochKeyID: key.epochKeyID, publicKey: key.publicKey)
    }

    /// Files a message straight into the store, as an earlier life of the app did, with the lane floor it left.
    @discardableResult
    func file(_ m: Msg, floor: UInt64? = nil, at now: Int64 = t0) async throws -> String {
        let body = fixture.body(m)
        let entry = InboxEntry(
            key: FiledBody.key(scope: "scope-a", node: m.sender, envelopeID: body.envelopeID),
            lane: LaneKey(scope: "scope-a", node: m.sender, lane: m.lane),
            seq: m.unordered ? 0 : m.seq,
            filedAt: now,
            body: try body.serializedData(),
            signer: fixture.peer(m.sender).signer.publicKey.keyID.bytes)
        _ = try await store.file(entry)
        if let floor {
            try await store.setLaneFloor(entry.lane, floor: floor, skipped: [], at: now)
        }
        return entry.key
    }

    /// An ordered message of `node-a` on lane `chat`.
    func ordered(_ seq: UInt64, lane: String = "chat", sender: String = "node-a", size: Int = 10) -> Msg {
        Msg(sender: sender, lane: lane, seq: seq, size: size)
    }
}
