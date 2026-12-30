import Foundation

@testable import ThalmeshClient

/// A transport that keeps what is published. It can fail, and run a hook while a publish is under way.
actor FakeTransport: MailboxTransport {
    struct Published {
        let subject: String
        let payload: Data
        let msgID: String
    }

    private(set) var published: [Published] = []
    /// What the client library did, in order: `connect`, `fetch`, `publish`, `flush`, `returnHome`, `close`.
    private(set) var events: [String] = []
    private var failing = false
    private var inbound: [Result<[InboundMail], Error>] = []
    private var connectFailures = 0
    /// How long `fetch` waits when nothing is queued, in seconds (cancelling ends the wait).
    private var idleWait: TimeInterval = 0.01
    private var hook: (@Sendable () async -> Void)?
    private var connectHook: (@Sendable () async -> Void)?
    private var requestHandler: (@Sendable (String, Data) async throws -> Data)?
    private var flushHook: (@Sendable () async -> Void)?

    func setFailing(_ value: Bool) {
        failing = value
    }

    func setHook(_ value: (@Sendable () async -> Void)?) {
        hook = value
    }

    /// What answers `request`; without one every request finds no responders.
    func setRequestHandler(_ value: (@Sendable (String, Data) async throws -> Data)?) {
        requestHandler = value
    }

    func setFlushHook(_ value: (@Sendable () async -> Void)?) {
        flushHook = value
    }

    func setIdleWait(_ seconds: TimeInterval) {
        idleWait = seconds
    }

    /// Queues what the next `fetch` returns (or throws).
    func enqueue(_ result: Result<[InboundMail], Error>) {
        inbound.append(result)
    }

    /// The next `count` connects throw.
    func failConnects(_ count: Int) {
        connectFailures = count
    }

    func count(_ event: String) -> Int {
        events.filter { $0 == event }.count
    }

    /// Runs in every `connect`, before it returns or throws.
    func setConnectHook(_ value: (@Sendable () async -> Void)?) {
        connectHook = value
    }

    func connect() async throws {
        events.append("connect")
        await connectHook?()
        if connectFailures > 0 {
            connectFailures -= 1
            throw ThalmeshClientError.noHubReachable(scope: "scope-a", cause: nil)
        }
    }

    var connectedHub: URL? {
        nil
    }

    func fetch() async throws -> [InboundMail] {
        events.append("fetch")
        if !inbound.isEmpty {
            return try inbound.removeFirst().get()
        }
        try await Task.sleep(nanoseconds: UInt64(idleWait * 1_000_000_000))
        return []
    }

    func publish(subject: String, payload: Data, msgID: String) async throws -> Bool {
        events.append("publish")
        await hook?()
        if failing {
            throw ThalmeshClientError.notConnected
        }
        published.append(Published(subject: subject, payload: payload, msgID: msgID))
        return false
    }

    func request(subject: String, payload: Data, timeout: TimeInterval) async throws -> Data {
        events.append("request")
        if let requestHandler {
            return try await requestHandler(subject, payload)
        }
        throw ThalmeshClientError.noResponders(subject: subject)
    }

    func flush() async throws {
        events.append("flush")
        await flushHook?()
    }

    func returnHome() async -> Bool {
        events.append("returnHome")
        return false
    }

    func close() async {
        events.append("close")
    }
}
