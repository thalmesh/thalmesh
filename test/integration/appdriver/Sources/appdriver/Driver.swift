import Foundation
import ThalmeshClient

/// Pulls the mailbox, runs every message through the Receiver, sends the
/// end-to-end acks and acks the hub message.
final class Driver {
    private let transport: NatsMailboxTransport
    private let receiver: Receiver
    private let batcher: AckBatcher
    private let sink: OutputSink
    private let count: Int
    private let timeout: TimeInterval
    private let quiet: TimeInterval = 3

    init(config: DriverConfig, count: Int, timeout: TimeInterval, sink: OutputSink) throws {
        let scopeConfig = try config.scopeConfig()
        try scopeConfig.validate()
        transport = try NatsMailboxTransport(config: scopeConfig)
        let roster = try config.staticRoster()
        let codec = InterimSealCodec()
        let context = Receiver.Context(
            scope: config.scope, mailbox: config.mailbox, codec: codec,
            keys: try config.epochKeys(), roster: roster)
        receiver = Receiver(context: context, inbox: MemoryInbox(), sink: sink, ackSink: sink)
        let sealer = EnvelopeSealer(
            scope: config.scope, nodeID: config.node, signer: try config.signingIdentity(),
            codec: codec, roster: roster)
        batcher = AckBatcher(sealer: sealer, transport: transport)
        self.sink = sink
        self.count = count
        self.timeout = timeout
    }

    /// Returns the process exit code.
    func run() async -> Int32 {
        let start = Date()
        var quietSince: Date?
        do {
            try await transport.connect()
            log("connected to \(await transport.connectedHub()?.absoluteString ?? "?")")
        } catch {
            log("cannot connect: \(error)")
            return 1
        }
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
                await finish()
                return 1
            }
            await pullOnce()
            if Date().timeIntervalSince(lastHomeCheck) >= 5 {
                lastHomeCheck = Date()
                _ = try? await transport.returnHome()
            }
        }
        await finish()
        log("done: \(await sink.delivered) bodies, counts \(await receiver.counts)")
        return 0
    }

    private func pullOnce() async {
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
            let outcome = await receiver.receive(payload: item.payload, subject: item.subject, now: now)
            log("seq \(item.streamSequence) delivered=\(item.delivered): \(outcome.result)")
            if let target = outcome.ackTo {
                await batcher.add(target, now: now)
            }
            // The receiver filed or dropped it; the hub may stop redelivering.
            try? await item.ack()
        }
        await receiver.tick(now: Self.nowMs())
        // Send the end-to-end acks now (the batcher would wait up to 2 s), then flush hub acks.
        await batcher.flushAll(now: Self.nowMs())
        try? await transport.flush()
    }

    private func finish() async {
        await batcher.flushAll(now: Self.nowMs())
        try? await transport.flush()
        let failed = await batcher.failed
        if failed > 0 {
            log("warning: \(failed) end-to-end ack(s) failed to publish")
        }
        await transport.close()
    }

    static func nowMs() -> Int64 {
        Int64(Date().timeIntervalSince1970 * 1000)
    }
}
