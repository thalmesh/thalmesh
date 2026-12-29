import Foundation
import XCTest

@testable import ThalmeshClient

/// Closing and cancelling while the transport is busy: no link leaks, no healthy link is lost.
final class CancellationTests: TransportTestCase {
    /// Starts `connect()` and waits until the attempt is under way.
    private func startConnecting(_ transport: NatsMailboxTransport) async -> Task<Void, Error> {
        let before = ConnectProbe.shared.attempts
        let connecting = Task { try await transport.connect() }
        let started = await eventually(5) { ConnectProbe.shared.attempts > before }
        XCTAssertTrue(started, "the connect attempt never started")
        return connecting
    }

    func testCloseDuringConnectKeepsNoLink() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user, connectTimeout: 10))
        hub.pause()
        let connecting = await startConnecting(transport)

        await transport.close()
        hub.resume()
        do {
            try await connecting.value
            XCTFail("connect succeeded after close")
        } catch ThalmeshClientError.notConnected {}
        let current = await transport.connectedHub
        XCTAssertNil(current)
        let gone = await eventually(5) { try await hub.connectionCount() == 0 }
        XCTAssertTrue(gone, "the hub still sees the connection that finished after close")
    }

    func testCancelledConnectThrowsCancellationAndKeepsNoLink() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user, connectTimeout: 10))
        hub.pause()
        let connecting = await startConnecting(transport)

        connecting.cancel()
        hub.resume()
        do {
            try await connecting.value
            XCTFail("a cancelled connect succeeded")
        } catch is CancellationError {
        } catch {
            XCTFail("expected CancellationError, got \(error)")
        }
        let current = await transport.connectedHub
        XCTAssertNil(current)
        let gone = await eventually(5) { try await hub.connectionCount() == 0 }
        XCTAssertTrue(gone)
    }

    func testCloseFromACancelledTaskStillClosesTheConnection() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user))
        try await transport.connect()
        let open = await eventually(5) { try await hub.connectionCount() == 1 }
        XCTAssertTrue(open)

        let closing = Task {
            while !Task.isCancelled {
                await Task.yield()
            }
            await transport.close()
        }
        closing.cancel()
        await closing.value
        let gone = await eventually(5) { try await hub.connectionCount() == 0 }
        XCTAssertTrue(gone, "a close from a cancelled task left the connection open")
    }

    func testConnectThatTimesOutClosesTheLateConnection() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user, connectTimeout: 0.5))
        hub.pause()
        do {
            try await transport.connect()
            XCTFail("connected to a frozen hub")
        } catch ThalmeshClientError.noHubReachable {}
        hub.resume()
        let current = await transport.connectedHub
        XCTAssertNil(current)
        let gone = await eventually(5) { try await hub.connectionCount() == 0 }
        XCTAssertTrue(gone, "the hub still sees a connection that finished after the timeout")
    }

    func testCancelledFetchKeepsTheLink() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user, fetchExpires: 5))
        try await transport.connect()

        let fetching = Task { try await transport.fetch() }
        try await Task.sleep(nanoseconds: 400_000_000)
        fetching.cancel()
        do {
            _ = try await fetching.value
            XCTFail("a cancelled fetch returned")
        } catch is CancellationError {
        } catch {
            XCTFail("expected CancellationError, got \(error)")
        }
        let current = await transport.connectedHub
        XCTAssertEqual(current, hub.url, "a cancelled fetch dropped a healthy link")
        _ = try await transport.publish(subject: ownSubject, payload: Data([1]), msgID: "after-cancel")
    }

    func testReturnHomeWorksAfterACancelledFetch() async throws {
        let user = try HubUser.make()
        let preferred = try deadHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [preferred.url, fallback.url], user: user, fetchExpires: 5))
        try await transport.connect()
        let fetching = Task { try await transport.fetch() }
        try await Task.sleep(nanoseconds: 400_000_000)
        fetching.cancel()
        _ = try? await fetching.value

        try await preferred.start()
        let moved = await transport.returnHome()
        XCTAssertTrue(moved, "the in-flight count did not return to 0 after the cancelled fetch")
    }

    func testReturnHomeWorksAfterAFailedPublish() async throws {
        let user = try HubUser.make()
        let preferred = try deadHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [preferred.url, fallback.url], user: user))
        try await transport.connect()
        do {
            _ = try await transport.publish(subject: "scope-a.no-stream", payload: Data([1]), msgID: "x")
            XCTFail("published to a subject no stream takes")
        } catch {}

        try await preferred.start()
        let moved = await transport.returnHome()
        XCTAssertTrue(moved, "the in-flight count did not return to 0 after the failed publish")
    }
}
