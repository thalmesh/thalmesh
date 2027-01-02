import Foundation
import Nats

/// `MailboxTransport` over NATS and JetStream, through the scope's hubs in order of preference.
///
/// There is one link at a time. It is dropped at once when the hub stops answering (a pull, publish or flush
/// runs out of time) or the connection is lost; the next `connect()` then walks the hub list from the top.
/// A link is not reconnected in place, so the client library's own reconnect settings are not offered.
public actor NatsMailboxTransport: MailboxTransport {
    /// Opens a link to one hub, one try.
    typealias Opener = @Sendable (URL, ScopeConfig) async throws -> HubLink

    /// The pauses between the tries of a login that a hub refuses, in seconds.
    static let loginPauses: [TimeInterval] = [0.2, 0.5, 1]

    private let config: ScopeConfig
    private let opener: Opener
    private let loginPauses: [TimeInterval]
    private var link: HubLink?
    /// Fetches, publishes and flushes under way on `link`; `returnHome()` does not swap the link meanwhile.
    private var running = 0
    /// Bumped by `close()`; an open that finishes after a bump belongs to a transport that was closed meanwhile.
    private var generation = 0

    /// Creates a transport for `config`. Throws what `config.validate()` throws.
    public init(config: ScopeConfig) throws {
        try self.init(config: config, loginPauses: Self.loginPauses) { url, config in
            try await HubLink.open(url: url, config: config)
        }
    }

    /// As the public one, with the pauses and the way a link is opened (for tests).
    init(config: ScopeConfig, loginPauses: [TimeInterval], opener: @escaping Opener) throws {
        try config.validate()
        self.config = config
        self.loginPauses = loginPauses
        self.opener = opener
    }

    /// The hub the link goes to, nil without a link.
    public var connectedHub: URL? {
        link?.url
    }

    /// Opens a link to the first hub that answers; does nothing when a link exists. A hub that refuses the login is
    /// tried a few more times, with less than two seconds of pauses, before the next one: a hub refuses valid logins
    /// while it reloads its config, which it does after every roster change.
    ///
    /// Throws `noHubReachable` when none opens, carrying the last error seen (a TLS or CA failure, a refused
    /// NKEY, a missing consumer, a timeout). Cancelling the task throws `CancellationError` instead, and a
    /// `close()` during the connect makes it throw `notConnected`; in both cases no link is kept.
    public func connect() async throws {
        let started = generation
        var lastError: Error?
        for url in config.hubs.urls {
            if link != nil {
                return
            }
            try Task.checkCancellation()
            if generation != started {
                throw ThalmeshClientError.notConnected
            }
            do {
                guard let opened = try await openRetryingLogin(url, started: started) else {
                    return
                }
                try await adopt(opened, started: started)
                return
            } catch is CancellationError {
                throw CancellationError()
            } catch ThalmeshClientError.notConnected {
                throw ThalmeshClientError.notConnected
            } catch {
                if Task.isCancelled {
                    throw CancellationError()
                }
                lastError = error
            }
        }
        if link != nil {
            return
        }
        if generation != started {
            throw ThalmeshClientError.notConnected
        }
        throw ThalmeshClientError.noHubReachable(scope: config.scope, cause: lastError.map { "\($0)" })
    }

    /// Opens a link to `url`; after a refused login, and only then, again after each of `loginPauses`. Throws the error
    /// of the last try. Nil when another `connect()` installed a link during a pause. Cancelling ends a pause at once;
    /// after a `close()` no further try starts.
    private func openRetryingLogin(_ url: URL, started: Int) async throws -> HubLink? {
        for pause in loginPauses {
            do {
                return try await opener(url, config)
            } catch where Self.isRefusedLogin(error) {
                try await Task.sleep(nanoseconds: sleepNanoseconds(pause))
                if generation != started {
                    throw ThalmeshClientError.notConnected
                }
                if link != nil {
                    return nil
                }
            }
        }
        return try await opener(url, config)
    }

    /// What a login gets that meets a reload: "Authorization Violation", or the connection closed without a word.
    /// A hub that nobody listens on gives another error.
    static func isRefusedLogin(_ error: Error) -> Bool {
        switch error {
        case NatsError.ServerError.authorizationViolation:
            return true
        case NatsError.ConnectError.io(let cause):
            if case NatsError.ClientError.connectionClosed = cause {
                return true
            }
            return false
        default:
            return false
        }
    }

    /// Installs `opened` as the link, or closes it when the connect was cancelled, `close()` ran meanwhile or
    /// another `connect()` installed a link first.
    private func adopt(_ opened: HubLink, started: Int) async throws {
        if Task.isCancelled {
            await Self.discard(opened)
            throw CancellationError()
        }
        if generation != started {
            await Self.discard(opened)
            throw ThalmeshClientError.notConnected
        }
        if link != nil {
            await opened.close(flushFirst: false)
            return
        }
        install(opened)
    }

    /// Pulls up to `fetchBatch` messages, waiting up to `fetchExpires`.
    ///
    /// Any failure drops the link, except cancellation, which throws `CancellationError` and keeps it. Running
    /// out of time (`fetchExpires` plus `connectTimeout`) is reported as `notConnected`. An empty pull that ended
    /// late counts only once the hub answers a further request within `connectTimeout`.
    public func fetch() async throws -> [InboundMail] {
        let batch = config.fetchBatch
        let expires = config.fetchExpires
        let (mails, late) = try await perform(timeout: expires + config.connectTimeout, dropOnAnyError: true) { link in
            let started = ContinuousClock.now
            let mails = try await link.fetch(batch: batch, expires: expires)
            // A hub answers an empty pull by `expires`. nats.swift gives up by itself, without an error, a second
            // later, so an empty result that late says nothing: the hub is gone, or the link is slow.
            return (mails, mails.isEmpty && ContinuousClock.now - started >= .seconds(expires + 0.95))
        }
        if late, !Task.isCancelled {
            try await perform(timeout: config.connectTimeout, dropOnAnyError: true) { try await $0.prove() }
        }
        // A cancelled pull ends quietly with what it had; messages already received are not thrown away.
        if mails.isEmpty, Task.isCancelled {
            throw CancellationError()
        }
        return mails
    }

    /// Publishes with `Nats-Msg-Id = msgID` and waits for the stream's ack. Returns true for a duplicate.
    ///
    /// Running out of time (`connectTimeout`) drops the link and throws `notConnected`; other errors pass
    /// through and keep the link.
    public func publish(subject: String, payload: Data, msgID: String) async throws -> Bool {
        try await perform(timeout: config.connectTimeout, dropOnAnyError: false) { link in
            try await link.publish(subject: subject, payload: payload, msgID: msgID)
        }
    }

    /// Sends a request and returns the reply. A service that does not answer within `timeout` throws
    /// `requestTimedOut` and keeps the link (the hub may be fine and only its service slow); a link that does not
    /// even give that answer within `timeout + connectTimeout` is dropped (`notConnected`). "No responders" throws
    /// `noResponders`, a subject the user may not publish to `permissionDenied`; both keep the link.
    public func request(subject: String, payload: Data, timeout: TimeInterval) async throws -> Data {
        try await perform(timeout: HubLink.clamp(timeout) + config.connectTimeout, dropOnAnyError: false) { link in
            try await link.request(subject: subject, payload: payload, timeout: timeout)
        }
    }

    /// Waits until the hub has everything sent so far. Call it before the app suspends, so acks are not lost.
    /// Running out of time (`connectTimeout`) drops the link and throws `notConnected`.
    public func flush() async throws {
        try await perform(timeout: config.connectTimeout, dropOnAnyError: false) { link in
            try await link.flush()
        }
    }

    /// Moves the link to the most preferred hub that answers, if one is preferred over the current one.
    ///
    /// Returns false, and changes nothing, without a link, while a fetch, publish or flush is under way (swapping
    /// would fail it; call this between pulls), or when the link changed while the new hub was opening.
    /// Each hub gets one try, also when it refuses the login: the current link works, and the caller asks again later.
    public func returnHome() async -> Bool {
        guard let current = link, running == 0 else {
            return false
        }
        let started = generation
        for url in config.hubs.better(than: current.url) {
            guard let candidate = try? await opener(url, config) else {
                continue
            }
            guard link === current, running == 0, generation == started else {
                await candidate.close(flushFirst: false)
                return false
            }
            install(candidate)
            await current.close(flushFirst: true)
            return true
        }
        return false
    }

    /// Flushes and closes the link.
    public func close() async {
        generation += 1
        let old = link
        link = nil
        await old?.close(flushFirst: true)
    }

    /// Closes a link nobody uses. Runs in a fresh task: the caller may be cancelled, which would cut the close short.
    private static func discard(_ unused: HubLink) async {
        await Task { await unused.close(flushFirst: false) }.value
    }

    private func install(_ opened: HubLink) {
        link = opened
        opened.onLost { [weak self, weak opened] in
            guard let opened else {
                return
            }
            Task { await self?.linkLost(opened) }
        }
    }

    private func linkLost(_ lost: HubLink) {
        if link === lost {
            drop(lost)
        }
    }

    /// Forgets `old` if it is still the link, and closes it in the background.
    private func drop(_ old: HubLink) {
        if link === old {
            link = nil
        }
        Task { await old.close(flushFirst: false) }
    }

    private func perform<T: Sendable>(
        timeout: TimeInterval,
        dropOnAnyError: Bool,
        _ operation: @escaping @Sendable (HubLink) async throws -> T
    ) async throws -> T {
        guard let current = link else {
            throw ThalmeshClientError.notConnected
        }
        running += 1
        defer { running -= 1 }
        do {
            return try await withTimeout(seconds: timeout) { try await operation(current) }
        } catch is TimeoutError {
            if Task.isCancelled {
                throw CancellationError()
            }
            drop(current)
            throw ThalmeshClientError.notConnected
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            if Task.isCancelled {
                throw CancellationError()
            }
            if dropOnAnyError {
                drop(current)
            }
            throw error
        }
    }
}
