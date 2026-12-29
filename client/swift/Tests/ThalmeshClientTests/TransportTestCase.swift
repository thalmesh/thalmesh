import Foundation
import XCTest

@testable import ThalmeshClient

/// The mailbox the tests' device uses.
let testMailbox = "mbx0device0a1"

/// A thread-safe counter for closures that must be `Sendable`.
final class Counter: @unchecked Sendable {
    private let lock = NSLock()
    private var number = 0

    var value: Int {
        lock.withLock { number }
    }

    func increment() {
        lock.withLock { number += 1 }
    }
}

/// Base of the tests that need a hub.
class TransportTestCase: XCTestCase {
    /// A hub that is not started (its port is reserved but nobody listens): a dead hub.
    func deadHub(users: [HubUser] = []) throws -> LoopbackHub {
        let hub = try LoopbackHub(users: users)
        addTeardownBlock { hub.stop() }
        return hub
    }

    /// A running hub that is stopped when the test ends.
    func startedHub(users: [HubUser]) async throws -> LoopbackHub {
        let hub = try deadHub(users: users)
        try await hub.start()
        return hub
    }

    func config(
        hubs: [URL],
        user: HubUser,
        fetchExpires: TimeInterval = 1,
        connectTimeout: TimeInterval = 3
    ) -> ScopeConfig {
        ScopeConfig(
            scope: "scope-a",
            mailbox: testMailbox,
            hubs: HubList(urls: hubs),
            credential: .nkeySeed(user.seed),
            createConsumerIfMissing: true,
            fetchExpires: fetchExpires,
            connectTimeout: connectTimeout)
    }

    /// A transport that is closed when the test ends.
    func transport(_ config: ScopeConfig) throws -> NatsMailboxTransport {
        let transport = try NatsMailboxTransport(config: config)
        addTeardownBlock { await transport.close() }
        return transport
    }

    var ownSubject: String {
        "scope-a.node.\(testMailbox).in"
    }

    /// Polls until `condition` holds, up to `seconds`.
    func eventually(_ seconds: TimeInterval = 5, _ condition: () async throws -> Bool) async -> Bool {
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if (try? await condition()) == true {
                return true
            }
            try? await Task.sleep(nanoseconds: 50_000_000)
        }
        return false
    }
}
