import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// One scope of a device, running: pulls the own mailbox, files and delivers what arrives, acks it to the
/// senders in batches, and resends what the destinations have not acked.
///
/// It owns one loop. Each turn pulls the mailbox (the transport waits for mail, so the turn is as long as
/// that wait), hands every message to the receiver and acks the hub message once the receiver returned, which
/// is after the envelope was filed, unless nothing was filed because of a local, transient failure
/// (`DropReason.isRetryable`): then the hub delivers it again, until `ScopeClientTiming.maxRedeliveries`. The
/// end-to-end ack to the sender is queued in the batcher while the hub ack is immediate, so a crash between
/// the two loses only the end-to-end ack and the sender resends. When the periodic work is due it flushes
/// ack batches, ticks the receiver, resends the outbox and, when the mailbox was quiet, tries to move to a more preferred hub. A failed
/// connect or pull waits with a growing, bounded backoff and tries again; once the link is back, every
/// queued outbox entry is republished at once.
///
/// Call `stop()` when done with it; a `ScopeClient` that is dropped while running keeps its loop alive.
public actor ScopeClient {
    /// The files that damaged SQLite stores were moved to when they were opened. When it is not empty, unsent
    /// messages (outbox) or the dedup window and held bodies (inbox) were lost: tell the user.
    public nonisolated let recoveredFrom: [URL]

    let transport: any MailboxTransport
    let receiver: Receiver
    let outbox: Outbox
    let batcher: AckBatcher
    let timing: ScopeClientTiming
    let clock: @Sendable () -> Int64
    let sleep: @Sendable (Int64) async throws -> Void
    var loop: Task<Void, Never>?
    var lastStep: Int64?
    var lastResend: Int64?
    var lastHome: Int64?
    var kickPending = false
    var counters: [String: Int] = [:]
    var lifecycle: Task<Void, Never>?

    /// Creates a client over parts that share `transport`: the outbox and the batcher publish through it, and
    /// the outbox is the receiver's `AckSink`.
    /// - Parameters:
    ///   - clock: unix ms; every call into the parts uses it.
    ///   - sleep: waits the given ms; throws when the task is cancelled.
    public init(
        transport: any MailboxTransport,
        receiver: Receiver,
        outbox: Outbox,
        batcher: AckBatcher,
        timing: ScopeClientTiming = ScopeClientTiming(),
        clock: @escaping @Sendable () -> Int64 = { Int64(Date().timeIntervalSince1970 * 1000) },
        sleep: @escaping @Sendable (Int64) async throws -> Void = { try await Task.sleep(nanoseconds: UInt64($0) * 1_000_000) }
    ) {
        self.transport = transport
        self.receiver = receiver
        self.outbox = outbox
        self.batcher = batcher
        self.timing = timing
        self.clock = clock
        self.sleep = sleep
        recoveredFrom = [
            (receiver.store as? SQLiteInboxStore)?.recoveredFrom,
            (outbox.store as? SQLiteOutboxStore)?.recoveredFrom,
        ].compactMap { $0 }
    }

    /// How often things happened: `redelivery.capped` (a hub message acked although it could not be filed,
    /// because the hub had delivered it `maxRedeliveries` times).
    public var counts: [String: Int] {
        counters
    }

    /// Starts the loop. Does nothing when it runs. `start`, `stop`, `suspend` and `resume` run one after the
    /// other in the order they were called, so one in progress never closes a loop another one started.
    public func start() async {
        await inLifecycle { await $0.beginLoop() }
    }

    /// Ends the loop (promptly: a pull under way is cancelled) and closes the link. Acks still waiting in
    /// the batcher are not sent; use `suspend()` for that.
    public func stop() async {
        await inLifecycle { await $0.endAndClose(flushing: false) }
    }

    /// For the app going to the background: ends the loop, sends the waiting acks, waits until the hub has
    /// everything and closes the link. `resume()` starts again.
    public func suspend() async {
        await inLifecycle { await $0.endAndClose(flushing: true) }
    }

    /// Starts the loop again after `suspend()`.
    public func resume() async {
        await start()
    }

    /// Seals `body` for `node`, files it and publishes it; the loop resends it until it is acked. See `Outbox.send`.
    /// The message is filed first, so it survives when the app is killed while the client connects; then `send`
    /// connects (nothing happens when a link exists) and publishes. When the connect fails `send` still returns
    /// normally, and the loop republishes the message as soon as the link is back, also after a restart. It
    /// throws only when the message was not filed. A `once` message is not sent again after a kill.
    /// `idempotencyKey`: see `Outbox.send`.
    @discardableResult
    public func send(_ body: TMBody, to node: String, idempotencyKey: String? = nil) async throws -> Data {
        let id = try await outbox.file(body, to: node, now: clock(), idempotencyKey: idempotencyKey)
        do {
            try await transport.connect()
        } catch {
            kickPending = true
        }
        do {
            try await outbox.publishFiled(id, now: clock())
        } catch {
            // The store failed after the message was filed. An error would make the caller send it a second time.
            await outbox.count("store.failed")
            kickPending = true
        }
        return id
    }

    /// Hands a newer verified roster of the scope to the receiver, the outbox and the ack batcher.
    public func setRoster(_ roster: Roster) async {
        await receiver.setRoster(roster)
        await outbox.setRoster(roster)
        await batcher.setRoster(roster)
    }

    private func inLifecycle(_ work: @escaping @Sendable (ScopeClient) async -> Void) async {
        let previous = lifecycle
        let task = Task {
            await previous?.value
            await work(self)
        }
        lifecycle = task
        await task.value
    }

    func beginLoop() {
        if loop == nil {
            loop = Task { await self.run() }
        }
    }

    func endAndClose(flushing: Bool) async {
        await endLoop()
        if flushing {
            await batcher.flushAll(now: clock())
            try? await transport.flush()
        }
        await transport.close()
    }

    private func endLoop() async {
        guard let running = loop else {
            return
        }
        loop = nil
        running.cancel()
        await running.value
    }
}
