import Foundation
import Nats
import XCTest

@testable import ThalmeshClient

/// A hub that refuses a login is tried again a few times, because it does that to valid logins while it reloads.
final class LoginRetryTests: TransportTestCase {
    /// A transport whose first `refusals` opens are refused; `tries` counts the opens.
    private func transport(
        _ config: ScopeConfig, pauses: [TimeInterval], refusals: Int, tries: Counter,
        refusal: any Error & Sendable = NatsError.ServerError.authorizationViolation
    ) throws -> NatsMailboxTransport {
        let transport = try NatsMailboxTransport(config: config, loginPauses: pauses) { url, config in
            tries.increment()
            if tries.value <= refusals {
                throw refusal
            }
            return try await HubLink.open(url: url, config: config)
        }
        addTeardownBlock { await transport.close() }
        return transport
    }

    func testALoginRefusedOnceConnectsToTheSameHub() async throws {
        let user = try HubUser.make()
        let preferred = try await startedHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let tries = Counter()
        let transport = try transport(
            config(hubs: [preferred.url, fallback.url], user: user), pauses: [0.01, 0.01], refusals: 1, tries: tries)

        try await transport.connect()
        let current = await transport.connectedHub
        XCTAssertEqual(current, preferred.url)
        XCTAssertEqual(tries.value, 2)
    }

    /// A reload can also close the connection of a valid login without an error text.
    func testAConnectionClosedDuringTheLoginIsTriedAgain() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let tries = Counter()
        let transport = try transport(
            config(hubs: [hub.url], user: user), pauses: [0.01], refusals: 1, tries: tries,
            refusal: NatsError.ConnectError.io(NatsError.ClientError.connectionClosed))
        try await transport.connect()
        XCTAssertEqual(tries.value, 2)
    }

    func testAPauseEndsWithTheLinkOfAnotherConnect() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let tries = Counter()
        let transport = try transport(
            config(hubs: [hub.url], user: user), pauses: [3], refusals: 1, tries: tries)
        let first = Task { try await transport.connect() }
        let tried = await eventually { tries.value == 1 }
        XCTAssertTrue(tried)
        try await transport.connect()
        try await first.value
        XCTAssertEqual(tries.value, 2, "the first connect opened a second link")
    }

    /// The hub's own refusal, not a made-up one.
    func testAnUnknownUserGetsThePlainErrorAfterTheLastTry() async throws {
        let hub = try await startedHub(users: [])
        let tries = Counter()
        let transport = try transport(
            config(hubs: [hub.url], user: HubUser.make()), pauses: [0.01, 0.01], refusals: 0, tries: tries)
        do {
            try await transport.connect()
            XCTFail("an unknown user connected")
        } catch ThalmeshClientError.noHubReachable(_, let cause) {
            XCTAssertEqual(cause, "\(NatsError.ServerError.authorizationViolation)")
        }
        XCTAssertEqual(tries.value, 3)
    }

    func testAnotherErrorIsNotRetried() async throws {
        let tries = Counter()
        let transport = try transport(
            config(hubs: [deadHub().url], user: HubUser.make()), pauses: [0.01, 0.01], refusals: 0, tries: tries)
        do {
            try await transport.connect()
            XCTFail("connected to a dead hub")
        } catch ThalmeshClientError.noHubReachable {}
        XCTAssertEqual(tries.value, 1)
    }

    func testCancellingEndsThePauseAtOnce() async throws {
        let tries = Counter()
        let transport = try transport(
            config(hubs: [deadHub().url], user: HubUser.make()), pauses: [60], refusals: .max, tries: tries)
        let connecting = Task { try await transport.connect() }
        let tried = await eventually { tries.value == 1 }
        XCTAssertTrue(tried)
        let started = Date()
        connecting.cancel()
        do {
            try await connecting.value
            XCTFail("a cancelled connect succeeded")
        } catch is CancellationError {}
        XCTAssertLessThan(Date().timeIntervalSince(started), 10)
        XCTAssertEqual(tries.value, 1)
    }

    func testCloseDuringThePauseStartsNoFurtherTry() async throws {
        let tries = Counter()
        let transport = try transport(
            config(hubs: [deadHub().url, deadHub().url], user: HubUser.make()),
            pauses: [3], refusals: .max, tries: tries)
        let connecting = Task { try await transport.connect() }
        let tried = await eventually { tries.value == 1 }
        XCTAssertTrue(tried)
        await transport.close()
        do {
            try await connecting.value
            XCTFail("connect succeeded after close")
        } catch ThalmeshClientError.notConnected {}
        XCTAssertEqual(tries.value, 1)
    }
}
