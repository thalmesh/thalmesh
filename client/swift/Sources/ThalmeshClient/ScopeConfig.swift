import Foundation
import ThalmeshMessaging

/// Everything the transport needs to know about one scope and this device in it.
public struct ScopeConfig: Sendable {
    /// The scope id.
    public var scope: String
    /// This device's mailbox id.
    public var mailbox: String
    /// The scope's hubs in order of preference.
    public var hubs: HubList
    /// The device's NKEY.
    public var credential: NatsCredential
    /// A PEM file with the CA that signed the hubs' certificates; nil uses the system roots.
    public var rootCertificate: URL?
    /// Name of the durable pull consumer on the `MAIL` stream.
    public var consumerName: String
    /// Whether connecting may create the durable consumer if the hub does not have it yet. With false (the
    /// default) a missing consumer fails the connect with `consumerMissing`; hubs normally provide it.
    public var createConsumerIfMissing: Bool
    /// Most messages one `fetch` asks for.
    public var fetchBatch: Int
    /// How long a `fetch` waits for messages.
    public var fetchExpires: TimeInterval
    /// Interval of the client's pings to the hub.
    public var pingInterval: TimeInterval
    /// Time limit for opening a link, and (added to `fetchExpires` for pulls) for each hub request.
    public var connectTimeout: TimeInterval

    /// Creates a configuration. `consumerName` defaults to `mb-<mailbox>`.
    public init(
        scope: String,
        mailbox: String,
        hubs: HubList,
        credential: NatsCredential,
        rootCertificate: URL? = nil,
        consumerName: String? = nil,
        createConsumerIfMissing: Bool = false,
        fetchBatch: Int = 64,
        fetchExpires: TimeInterval = 5,
        pingInterval: TimeInterval = 5,
        connectTimeout: TimeInterval = 5
    ) {
        self.scope = scope
        self.mailbox = mailbox
        self.hubs = hubs
        self.credential = credential
        self.rootCertificate = rootCertificate
        self.consumerName = consumerName ?? "mb-\(mailbox)"
        self.createConsumerIfMissing = createConsumerIfMissing
        self.fetchBatch = fetchBatch
        self.fetchExpires = fetchExpires
        self.pingInterval = pingInterval
        self.connectTimeout = connectTimeout
    }

    /// The subject this device's envelopes arrive on: `<scope>.node.<mailbox>.in`. Throws for a reserved or
    /// malformed scope or mailbox.
    public func mailboxSubject() throws -> String {
        try TMSubjects.nodeMailbox(scope: scope, mailbox: mailbox)
    }

    /// Checks the configuration, in this order: subject tokens, hub schemes, at least one hub, fetch limits,
    /// time limits (`fetchExpires` and `connectTimeout` must be finite and above 0).
    public func validate() throws {
        _ = try mailboxSubject()
        try hubs.validate()
        if hubs.isEmpty {
            throw ThalmeshClientError.invalidConfig("scope \(scope) has no hubs")
        }
        if fetchBatch < 1 || fetchExpires <= 0 {
            throw ThalmeshClientError.invalidConfig("fetchBatch must be at least 1 and fetchExpires above 0")
        }
        if !fetchExpires.isFinite || !connectTimeout.isFinite || connectTimeout <= 0 {
            throw ThalmeshClientError.invalidConfig("fetchExpires and connectTimeout must be finite and above 0")
        }
    }
}
