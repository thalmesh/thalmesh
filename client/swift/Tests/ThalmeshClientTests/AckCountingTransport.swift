import Foundation

@testable import ThalmeshClient

/// Forwards to another transport and counts the hub acks of the messages it handed out.
final class AckCountingTransport: MailboxTransport, @unchecked Sendable {
    private let inner: any MailboxTransport
    private let acks = Counter()

    init(_ inner: any MailboxTransport) {
        self.inner = inner
    }

    var ackCount: Int {
        acks.value
    }

    func connect() async throws {
        try await inner.connect()
    }

    var connectedHub: URL? {
        get async { await inner.connectedHub }
    }

    func fetch() async throws -> [InboundMail] {
        let acks = self.acks
        return try await inner.fetch().map { mail in
            InboundMail(
                subject: mail.subject, payload: mail.payload, streamSequence: mail.streamSequence,
                delivered: mail.delivered
            ) {
                try await mail.ack()
                acks.increment()
            }
        }
    }

    func publish(subject: String, payload: Data, msgID: String) async throws -> Bool {
        try await inner.publish(subject: subject, payload: payload, msgID: msgID)
    }

    func request(subject: String, payload: Data, timeout: TimeInterval) async throws -> Data {
        try await inner.request(subject: subject, payload: payload, timeout: timeout)
    }

    func flush() async throws {
        try await inner.flush()
    }

    func returnHome() async -> Bool {
        await inner.returnHome()
    }

    func close() async {
        await inner.close()
    }
}
