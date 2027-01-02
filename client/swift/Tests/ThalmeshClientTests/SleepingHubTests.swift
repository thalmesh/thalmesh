import Foundation
import XCTest

@testable import ThalmeshClient

/// A hub that stops answering must cost a bounded time and the link, never a hang; and closing is final.
final class SleepingHubTests: TransportTestCase {
    private func connectedToSleepingHub() async throws -> (NatsMailboxTransport, LoopbackHub) {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user, connectTimeout: 1))
        try await transport.connect()
        hub.pause()
        return (transport, hub)
    }

    func testPublishToASleepingHubGivesUp() async throws {
        let (transport, _) = try await connectedToSleepingHub()
        let started = Date()
        do {
            _ = try await transport.publish(subject: ownSubject, payload: Data([1]), msgID: "x")
            XCTFail("published into a sleeping hub")
        } catch ThalmeshClientError.notConnected {}
        XCTAssertLessThan(Date().timeIntervalSince(started), 4)
        let current = await transport.connectedHub
        XCTAssertNil(current)
    }

    /// nats.swift's flush only pushes the local buffer to the socket, so a frozen hub does not make it wait;
    /// the timeout path it shares with publish and fetch is covered by those tests.
    func testFlushNeedsALink() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user))
        do {
            try await transport.flush()
            XCTFail("flush without a link")
        } catch ThalmeshClientError.notConnected {}
        try await transport.connect()
        try await transport.flush()
    }

    func testFetchFromASleepingHubGivesUp() async throws {
        let (transport, _) = try await connectedToSleepingHub()
        let started = Date()
        do {
            _ = try await transport.fetch()
            XCTFail("fetched from a sleeping hub")
        } catch ThalmeshClientError.notConnected {}
        XCTAssertLessThan(Date().timeIntervalSince(started), 5)
        let current = await transport.connectedHub
        XCTAssertNil(current)
    }

    /// nats.swift ends an unanswered pull without an error a second after `expires`, before our own limit when
    /// `connectTimeout` is longer: that is no answer from the hub either.
    func testAPullNobodyAnsweredIsNotAnEmptyMailbox() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user, connectTimeout: 5))
        try await transport.connect()
        hub.pause()
        do {
            _ = try await transport.fetch()
            XCTFail("fetched from a sleeping hub")
        } catch ThalmeshClientError.notConnected {}
    }

    /// A round trip above the second that nats.swift waits beyond `expires` makes every empty pull end late.
    func testASlowLinkIsNotADeadOne() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let slow = try SlowLink(to: hub.port)
        addTeardownBlock { slow.stop() }
        let url = try await slow.start()
        let transport = try transport(config(hubs: [url], user: user, connectTimeout: 10))
        try await transport.connect()
        slow.slow(by: 0.7)

        for _ in 0..<2 {
            let mails = try await transport.fetch()
            XCTAssertTrue(mails.isEmpty)
        }
        let current = await transport.connectedHub
        XCTAssertEqual(current, url)
    }

    func testCloseForgetsTheLink() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user))
        try await transport.connect()

        await transport.close()
        await transport.close()
        let current = await transport.connectedHub
        XCTAssertNil(current)
        do {
            _ = try await transport.fetch()
            XCTFail("fetch after close")
        } catch ThalmeshClientError.notConnected {}
        let closed = await eventually(5) { try await hub.connectionCount() == 0 }
        XCTAssertTrue(closed)

        try await transport.connect()
        let reopened = await transport.connectedHub
        XCTAssertEqual(reopened, hub.url, "a closed transport can connect again")
    }
}
