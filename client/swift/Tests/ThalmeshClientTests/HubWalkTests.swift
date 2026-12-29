import Foundation
import XCTest

@testable import ThalmeshClient

/// Which hub the transport uses: the walk down the list, losing a hub, going back, and racing calls.
final class HubWalkTests: TransportTestCase {
    func testSkipsADownHubAndReturnsHomeWhenItIsBack() async throws {
        let user = try HubUser.make()
        let preferred = try deadHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [preferred.url, fallback.url], user: user))

        try await transport.connect()
        var current = await transport.connectedHub
        XCTAssertEqual(current, fallback.url)
        let early = await transport.returnHome()
        XCTAssertFalse(early, "the preferred hub is still down")

        try await preferred.start()
        let moved = await transport.returnHome()
        XCTAssertTrue(moved)
        current = await transport.connectedHub
        XCTAssertEqual(current, preferred.url)
        let again = await transport.returnHome()
        XCTAssertFalse(again, "nothing is preferred over the first hub")
        _ = try await transport.fetch()
    }

    func testDropsTheLinkWhenTheHubStopsAndWalksFromTheTop() async throws {
        let user = try HubUser.make()
        let preferred = try await startedHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [preferred.url, fallback.url], user: user))
        try await transport.connect()
        var current = await transport.connectedHub
        XCTAssertEqual(current, preferred.url)

        preferred.stop()
        let dropped = await eventually(10) { await transport.connectedHub == nil }
        XCTAssertTrue(dropped, "the link survived its hub")
        do {
            _ = try await transport.fetch()
            XCTFail("fetch without a link")
        } catch ThalmeshClientError.notConnected {}

        try await transport.connect()
        current = await transport.connectedHub
        XCTAssertEqual(current, fallback.url)
        try await preferred.start()
        await transport.close()
        try await transport.connect()
        current = await transport.connectedHub
        XCTAssertEqual(current, preferred.url, "a new walk starts at the top")
    }

    func testConcurrentConnectDoesNotLeakASecondLink() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user))

        async let first: Void = transport.connect()
        async let second: Void = transport.connect()
        async let third: Void = transport.connect()
        _ = try await (first, second, third)

        let settled = await eventually(5) { try await hub.connectionCount() == 1 }
        XCTAssertTrue(settled, "the hub never settled on one connection")
        try await Task.sleep(nanoseconds: 500_000_000)
        let count = try await hub.connectionCount()
        XCTAssertEqual(count, 1)
        let current = await transport.connectedHub
        XCTAssertEqual(current, hub.url)
    }

    func testReturnHomeIsRefusedWhileAFetchRuns() async throws {
        let user = try HubUser.make()
        let preferred = try deadHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [preferred.url, fallback.url], user: user, fetchExpires: 2))
        try await transport.connect()
        try await preferred.start()

        async let pull = transport.fetch()
        try await Task.sleep(nanoseconds: 400_000_000)
        let moved = await transport.returnHome()
        XCTAssertFalse(moved)
        let mails = try await pull
        XCTAssertEqual(mails.count, 0, "the fetch ran to its end")
        let current = await transport.connectedHub
        XCTAssertEqual(current, fallback.url)
        let later = await transport.returnHome()
        XCTAssertTrue(later, "between fetches the move works")
    }

    func testReturnHomeDoesNotOverwriteALinkThatChangedWhileItOpened() async throws {
        let user = try HubUser.make()
        let preferred = try deadHub(users: [user])
        let fallback = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [preferred.url, fallback.url], user: user, connectTimeout: 4))
        try await transport.connect()
        // The preferred hub is back but frozen: opening it hangs until it is thawed.
        try await preferred.start()
        preferred.pause()

        let moving = Task { await transport.returnHome() }
        try await Task.sleep(nanoseconds: 300_000_000)
        await transport.close()
        preferred.resume()

        let moved = await moving.value
        XCTAssertFalse(moved, "the link it meant to replace was gone")
        let current = await transport.connectedHub
        XCTAssertNil(current)
        let closed = await eventually(5) { try await preferred.connectionCount() == 0 }
        XCTAssertTrue(closed, "the link opened for nothing was left open")
    }
}
