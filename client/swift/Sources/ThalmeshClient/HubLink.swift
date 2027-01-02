import Foundation
import JetStream
import Nats
import ThalmeshMessaging

/// An open connection to one hub with the device's pull consumer on it.
///
/// A link never reconnects by itself: once the connection is lost the link is finished, and the owner opens a
/// new one.
final class HubLink: @unchecked Sendable {
    let url: URL
    private let client: NatsClient
    private let jetStream: JetStreamContext
    private let consumer: Consumer
    private let lock = NSLock()
    private var lost = false
    private var closed = false
    private var lostHandler: (@Sendable () -> Void)?

    private init(url: URL, client: NatsClient, jetStream: JetStreamContext, consumer: Consumer) {
        self.url = url
        self.client = client
        self.jetStream = jetStream
        self.consumer = consumer
        client.on([.disconnected, .closed]) { [weak self] _ in
            self?.markLost()
        }
    }

    /// Connects to `url` and finds (or creates) the consumer, all within `config.connectTimeout`.
    ///
    /// The client is closed again on any failure, and also when the connect finishes after the caller gave up
    /// (timeout or cancellation), so an abandoned attempt never leaves a connection open.
    static func open(url: URL, config: ScopeConfig) async throws -> HubLink {
        let client = try makeClient(url: url, config: config)
        return try await withTimeout(
            seconds: config.connectTimeout,
            onTimeout: { _ = try? await client.close() },
            onLate: { late in await late.close(flushFirst: false) }
        ) {
            do {
                ConnectProbe.shared.attempted()
                try await client.connect()
                let jetStream = JetStreamContext(client: client)
                let consumer = try await findConsumer(in: jetStream, config: config)
                return HubLink(url: url, client: client, jetStream: jetStream, consumer: consumer)
            } catch {
                _ = try? await client.close()
                throw error
            }
        }
    }

    private static func makeClient(url: URL, config: ScopeConfig) throws -> NatsClient {
        let options = NatsClientOptions()
            .url(url)
            // The hub allows subscriptions only under the device's own inbox prefix.
            .inboxPrefix("_INBOX_\(config.mailbox).")
            .ignoreDiscoveredServers()
            .pingInterval(config.pingInterval)
            // The owner drops the link on the first disconnect and walks the hub list again.
            .maxReconnects(0)
        switch config.credential {
        case .nkeySeed(let seed):
            _ = options.nkey(seed)
        case .nkeySeedFile(let file):
            _ = options.nkeyFile(file)
        }
        if let root = config.rootCertificate {
            _ = options.rootCertificates(root)
        }
        return options.build()
    }

    private static func findConsumer(in jetStream: JetStreamContext, config: ScopeConfig) async throws -> Consumer {
        let stream = TMSubjects.streamMail
        if let existing = try await jetStream.getConsumer(stream: stream, name: config.consumerName) {
            return existing
        }
        guard config.createConsumerIfMissing else {
            throw ThalmeshClientError.consumerMissing(config.consumerName)
        }
        let settings = ConsumerConfig(
            durable: config.consumerName,
            deliverPolicy: .all,
            ackPolicy: .explicit,
            ackWait: NanoTimeInterval(60),
            filterSubject: try config.mailboxSubject(),
            maxAckPending: 1000)
        return try await jetStream.createOrUpdateConsumer(stream: stream, cfg: settings)
    }

    /// Calls `handler` once when the connection is lost or closed, at once if that already happened.
    func onLost(_ handler: @escaping @Sendable () -> Void) {
        lock.lock()
        let alreadyLost = lost
        if !alreadyLost {
            lostHandler = handler
        }
        lock.unlock()
        if alreadyLost {
            handler()
        }
    }

    private func markLost() {
        lock.lock()
        lost = true
        let handler = lostHandler
        lostHandler = nil
        lock.unlock()
        handler?()
    }

    /// Pulls up to `batch` messages, waiting up to `expires` seconds.
    func fetch(batch: Int, expires: TimeInterval) async throws -> [InboundMail] {
        var mails: [InboundMail] = []
        for try await message in try await consumer.fetch(batch: batch, expires: expires) {
            let meta = try message.metadata()
            mails.append(InboundMail(
                subject: message.subject,
                payload: message.payload ?? Data(),
                streamSequence: meta.streamSequence,
                delivered: meta.delivered,
                ack: { try await message.ack() }))
        }
        return mails
    }

    /// Asks the hub about the consumer: returns only when the hub answered.
    func prove() async throws {
        _ = try await consumer.info()
    }

    /// Publishes with a `Nats-Msg-Id` header and waits for the stream's ack. Returns true for a duplicate.
    func publish(subject: String, payload: Data, msgID: String) async throws -> Bool {
        var headers = NatsHeaderMap()
        headers.insert(try NatsHeaderName("Nats-Msg-Id"), NatsHeaderValue(msgID))
        let pending = try await jetStream.publish(subject, message: payload, headers: headers)
        return try await pending.wait().duplicate
    }

    /// The longest a single request may wait, in seconds; longer (and infinite) timeouts are cut to it.
    static let maxRequestTimeout: TimeInterval = 3600

    /// Sends a request and returns the reply's payload. Errors are the client library's own: `requestTimedOut`
    /// (or `CancellationError` when the task was cancelled), `noResponders`, `permissionDenied`, `notConnected`.
    /// `timeout` is clamped to 1 ms ... `maxRequestTimeout`; NaN counts as the maximum.
    func request(subject: String, payload: Data, timeout: TimeInterval) async throws -> Data {
        let wait = Self.clamp(timeout)
        do {
            return try await client.request(payload, subject: subject, timeout: wait).payload ?? Data()
        } catch NatsError.RequestError.timeout {
            // nats.swift reports a cancelled request as a timeout as well.
            if Task.isCancelled {
                throw CancellationError()
            }
            throw ThalmeshClientError.requestTimedOut(subject: subject)
        } catch NatsError.RequestError.noResponders {
            throw ThalmeshClientError.noResponders(subject: subject)
        } catch NatsError.RequestError.permissionDenied {
            throw ThalmeshClientError.permissionDenied(subject: subject)
        } catch is NatsError.ClientError {
            throw ThalmeshClientError.notConnected
        }
    }

    static func clamp(_ timeout: TimeInterval) -> TimeInterval {
        guard !timeout.isNaN else {
            return maxRequestTimeout
        }
        return min(max(timeout, 0.001), maxRequestTimeout)
    }

    /// Waits until the server has everything written so far.
    func flush() async throws {
        try await client.flush()
    }

    /// Closes the connection, flushing first when asked. Does nothing the second time.
    ///
    /// The work runs in a fresh task, so cancelling the caller does not cut it short. Each step is bounded by
    /// `timeout`; if one runs out the link is parked in the graveyard instead of being freed.
    func close(flushFirst: Bool, timeout: TimeInterval = 2) async {
        let already = lock.withLock { () -> Bool in
            defer { closed = true }
            return closed
        }
        if already {
            return
        }
        await Task { await self.shutDown(flushFirst: flushFirst, timeout: timeout) }.value
    }

    private func shutDown(flushFirst: Bool, timeout: TimeInterval) async {
        var timedOut = false
        if flushFirst {
            timedOut = await bounded(timeout) { try await self.client.flush() }
        }
        timedOut = await bounded(timeout) { try await self.client.close() } || timedOut
        // A link given up without a flush may be dead with a ping nobody will answer, which must not be freed.
        if timedOut || !flushFirst {
            LinkGraveyard.shared.keep(self)
        }
    }

    /// Runs `step` within `timeout`, ignoring its errors; returns whether it timed out.
    private func bounded(_ timeout: TimeInterval, _ step: @escaping @Sendable () async throws -> Void) async -> Bool {
        do {
            try await withTimeout(seconds: timeout, operation: step)
        } catch is TimeoutError {
            return true
        } catch {
            return false
        }
        return false
    }
}
