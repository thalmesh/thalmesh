import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

@testable import ThalmeshClient

/// A clock the test moves by hand, starting at `t0`.
final class ManualClock: @unchecked Sendable {
    private let lock = NSLock()
    private var current = t0

    func now() -> Int64 {
        lock.withLock { current }
    }

    func advance(_ ms: Int64) {
        lock.withLock { current += ms }
    }
}

/// Collects the waits a client asked for; they end at once (after a yield) so a test does not wait.
final class RecordedSleeps: @unchecked Sendable {
    private let lock = NSLock()
    private var all: [Int64] = []

    var values: [Int64] {
        lock.withLock { all }
    }

    func sleep(_ ms: Int64) async throws {
        lock.withLock { all.append(ms) }
        try Task.checkCancellation()
        await Task.yield()
    }
}

/// A `ScopeClient` for one device of the fixture scope over a `FakeTransport`, with in-memory stores.
final class ScopeClientFixture {
    let fixture = Fixture()
    let roster: Roster
    let transport = FakeTransport()
    let sink = RecordingSink()
    let clock = ManualClock()
    let sleeps = RecordedSleeps()
    let outbox: Outbox
    let client: ScopeClient

    /// `node-b` receives; `node-a` publishes an epoch key, so acks can be sealed to it.
    init(
        timing: ScopeClientTiming = ScopeClientTiming(), inbox: any InboxStore = InMemoryInboxStore(),
        outboxStore: any OutboxStore = InMemoryOutboxStore()
    ) throws {
        roster = try fixture.roster(publishing: ["node-a"])
        let sealer = EnvelopeSealer(node: "node-b", signer: fixture.peer("node-b").signer)
        outbox = Outbox(sealer: sealer, roster: roster, store: outboxStore, transport: transport)
        let receiver = Receiver(
            mailbox: fixture.receiver.mailbox, roster: roster, keys: fixture.keys, store: inbox,
            sink: sink, ackSink: outbox)
        let batcher = AckBatcher(sealer: sealer, roster: roster, transport: transport)
        let sleeps = self.sleeps
        let clock = self.clock
        client = ScopeClient(
            transport: transport, receiver: receiver, outbox: outbox, batcher: batcher, timing: timing,
            clock: { clock.now() }, sleep: { try await sleeps.sleep($0) })
    }

    /// A pulled message carrying `m` from `node-a`; `acked` runs when the hub message is acked.
    func mail(_ m: Msg, delivered: UInt64 = 1, acked: @escaping @Sendable () async -> Void = {}) throws -> InboundMail {
        let sealed = try fixture.seal(m)
        return InboundMail(
            subject: sealed.subject, payload: sealed.payload, streamSequence: 1, delivered: delivered, ack: acked)
    }

    /// Lets `total` ms pass while the client keeps hearing its hub: in steps, with a pull between each. One big
    /// jump of the clock would count as a sleep.
    func advanceLinked(_ total: Int64) async {
        var left = total
        while left > 0 {
            let step = min(left, 10_000)
            left -= step
            let pulls = await transport.count("fetch")
            clock.advance(step)
            _ = await eventually { await self.transport.count("fetch") > pulls + 1 }
        }
    }

    /// Polls until `condition` holds, up to `seconds`.
    func eventually(_ seconds: TimeInterval = 5, _ condition: () async -> Bool) async -> Bool {
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if await condition() {
                return true
            }
            try? await Task.sleep(nanoseconds: 10_000_000)
        }
        return false
    }
}
