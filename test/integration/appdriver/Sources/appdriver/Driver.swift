import Foundation
import ThalmeshClient

/// Pulls the mailbox, runs every message through the Receiver, sends the
/// end-to-end acks and acks the hub message.
final class Driver {
    private let config: DriverConfig
    private let transport: NatsMailboxTransport
    private let sink: OutputSink
    private let count: Int
    private let timeout: TimeInterval
    private let quiet: TimeInterval = 3

    init(config: DriverConfig, count: Int, timeout: TimeInterval, sink: OutputSink) throws {
        let scopeConfig = try config.scopeConfig()
        try scopeConfig.validate()
        transport = try NatsMailboxTransport(config: scopeConfig)
        self.config = config
        self.sink = sink
        self.count = count
        self.timeout = timeout
    }

    /// Returns the process exit code.
    func run() async -> Int32 {
        do {
            try await transport.connect()
            log("connected to \(await transport.connectedHub?.absoluteString ?? "?")")
        } catch {
            log("cannot connect: \(error)")
            return 1
        }
        let session: Session
        do {
            session = try await openSession()
        } catch {
            log("cannot start: \(error)")
            await transport.close()
            return 1
        }
        return await loop(session)
    }

    private struct Session {
        let receiver: Receiver
        let batcher: AckBatcher
    }

    /// Pulls the roster from the hub, verified against the pinned root, and builds what runs on it.
    private func openSession() async throws -> Session {
        let pull = try await HubRoster(transport: transport, root: try config.rootKey()).pull()
        log("roster: \(pull.roster.allNodes().count) node(s), \(pull.rejected.count) record(s) rejected")
        let receiver = Receiver(
            mailbox: config.mailbox, roster: pull.roster, keys: try config.epochKeys(),
            store: InMemoryInboxStore(), sink: sink, ackSink: sink)
        let sealer = EnvelopeSealer(node: config.node, signer: try config.signer())
        return Session(
            receiver: receiver, batcher: AckBatcher(sealer: sealer, roster: pull.roster, transport: transport))
    }

    private func loop(_ session: Session) async -> Int32 {
        let start = Date()
        var quietSince: Date?
        var lastHomeCheck = Date()
        while true {
            let delivered = await sink.delivered
            if delivered >= count {
                quietSince = quietSince ?? Date()
                if Date().timeIntervalSince(quietSince!) >= quiet {
                    break
                }
            } else if Date().timeIntervalSince(start) >= timeout {
                log("timeout: \(delivered) of \(count) bodies delivered")
                await finish(session.batcher)
                return 1
            }
            await pullOnce(session)
            if Date().timeIntervalSince(lastHomeCheck) >= 5 {
                lastHomeCheck = Date()
                _ = await transport.returnHome()
            }
        }
        await finish(session.batcher)
        log("done: \(await sink.delivered) bodies, counts \(await session.receiver.counts)")
        return 0
    }

    private func pullOnce(_ session: Session) async {
        let mail: [InboundMail]
        do {
            mail = try await transport.fetch()
        } catch {
            log("fetch failed: \(error); reconnecting")
            try? await Task.sleep(nanoseconds: 500_000_000)
            try? await transport.connect()
            return
        }
        for item in mail {
            let now = Self.nowMs()
            let outcome = await session.receiver.receive(payload: item.payload, subject: item.subject, now: now)
            log("seq \(item.streamSequence) delivered=\(item.delivered): \(outcome.result)")
            if let target = outcome.ackTo {
                await session.batcher.add(target, now: now)
            }
            // The receiver filed or dropped it; the hub may stop redelivering.
            try? await item.ack()
        }
        await session.receiver.tick(now: Self.nowMs())
        // Send the end-to-end acks now (the batcher would wait up to 2 s), then flush hub acks.
        await session.batcher.flushAll(now: Self.nowMs())
        try? await transport.flush()
    }

    private func finish(_ batcher: AckBatcher) async {
        await batcher.flushAll(now: Self.nowMs())
        try? await transport.flush()
        let failed = await batcher.counts["failed", default: 0]
        if failed > 0 {
            log("warning: \(failed) end-to-end ack(s) failed to publish")
        }
        await transport.close()
    }

    static func nowMs() -> Int64 {
        Int64(Date().timeIntervalSince1970 * 1000)
    }
}
