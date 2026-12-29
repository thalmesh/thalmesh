import Foundation

/// A device's connection to its scope's hubs: pull the own mailbox, publish to others.
public protocol MailboxTransport: Sendable {
    /// Opens a link to the first hub that answers. Does nothing when a link exists.
    func connect() async throws

    /// The hub the link goes to, nil without a link.
    var connectedHub: URL? { get async }

    /// Pulls up to the configured batch from the mailbox, waiting up to the configured time.
    /// Throws `notConnected` without a link, and when the hub does not answer in time (the link is dropped).
    func fetch() async throws -> [InboundMail]

    /// Publishes `payload` on `subject`; the hub treats a repeated `msgID` as a duplicate and stores nothing.
    /// Returns true for such a duplicate. Throws `notConnected` when the hub does not answer in time (the link
    /// is dropped; resend the same bytes after `connect()`).
    func publish(subject: String, payload: Data, msgID: String) async throws -> Bool

    /// Sends `payload` to `subject` and returns the one reply (hub service API, contracts 3.3).
    /// Throws `notConnected` without a link (or one that stopped answering), `requestTimedOut` when the service
    /// did not answer within `timeout`, `noResponders` when the hub is up but nobody serves `subject`, and
    /// `permissionDenied` when the hub refused the reply inbox. A publish the hub refuses is reported only
    /// asynchronously, so a subject this user may not send to ends as `requestTimedOut`.
    func request(subject: String, payload: Data, timeout: TimeInterval) async throws -> Data

    /// Waits until everything sent so far, acks included, has reached the hub.
    func flush() async throws

    /// Moves the link to a more preferred hub that answers again. Returns whether it moved.
    func returnHome() async -> Bool

    /// Flushes and closes the link.
    func close() async
}
