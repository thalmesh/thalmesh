import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

final class OutboxResendTests: XCTestCase {
    private let minute: Int64 = 60_000

    func testResendsBackOffFromTenMinutesToSixHours() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let outbox = f.outbox(transport: transport)
        try await outbox.send(f.body(), to: "node-b", now: t0)
        var resends: [Int64] = []
        var seen = 1
        for m in 1...(24 * 60) {
            try await outbox.resendDue(now: t0 + Int64(m) * minute)
            let now = await transport.published.count
            if now > seen {
                resends.append(Int64(m))
                seen = now
            }
        }
        XCTAssertEqual(resends, [10, 30, 70, 150, 310, 630, 990, 1350])
    }

    func testAResendSendsTheSameBytesAndId() async throws {
        let f = try SenderFixture()
        let transport = FakeTransport()
        let outbox = f.outbox(transport: transport)
        try await outbox.send(f.body(), to: "node-b", now: t0)
        try await outbox.resendDue(now: t0 + 9 * minute)
        let early = await transport.published.count
        XCTAssertEqual(early, 1)
        try await outbox.resendDue(now: t0 + 10 * minute)
        let both = await transport.published
        XCTAssertEqual(both.count, 2)
        XCTAssertEqual(both[0].payload, both[1].payload)
        XCTAssertEqual(both[0].msgID, both[1].msgID)
    }

    func testOnceIsNeverResentAndGoesAfterItsDeadlineAndSkew() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        try await outbox.send(f.body(once: true), to: "node-b", now: t0)
        let end = t0 + Outbox.onceLifetime + TMReceiverRules.skewMs
        try await outbox.resendDue(now: t0 + 5 * minute)
        try await outbox.resendDue(now: end)
        var left = await store.entries(scope: "scope-a").count
        XCTAssertEqual(left, 1)
        try await outbox.resendDue(now: end + 1)
        left = await store.entries(scope: "scope-a").count
        XCTAssertEqual(left, 0)
        let published = await transport.published.count
        let counts = await outbox.counts
        XCTAssertEqual(published, 1)
        XCTAssertEqual(counts["expired"], 1)
    }

    func testAnEntryExpiresAfterItsSevenDays() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        try await outbox.send(f.body(), to: "node-b", now: t0)
        let end = t0 + TMReceiverRules.defaultLifetimeMs + TMReceiverRules.skewMs
        try await outbox.resendDue(now: end)
        let alive = await store.entries(scope: "scope-a").count
        XCTAssertEqual(alive, 1)
        try await outbox.resendDue(now: end + 1)
        let gone = await store.entries(scope: "scope-a").count
        XCTAssertEqual(gone, 0)
    }

    func testARevokedDestinationIsDropped() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.setRoster(try f.fixture.roster(revoked: ["node-b"]))
        try await outbox.resendDue(now: t0 + 10 * minute)
        let left = await store.entries(scope: "scope-a").count
        let published = await transport.published.count
        let counts = await outbox.counts
        XCTAssertEqual(left, 0)
        XCTAssertEqual(published, 1)
        XCTAssertEqual(counts["dropped.revoked"], 1)
    }

    func testKickResendsAtOnceAndStartsTheWaitsOver() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        try await outbox.send(f.body(once: true), to: "node-b", now: t0)
        try await outbox.resendDue(now: t0 + 10 * minute)
        try await outbox.resendDue(now: t0 + 30 * minute)
        var entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.interval, 40 * minute)
        try await outbox.kick(node: "node-c", now: t0 + 31 * minute)
        var count = await transport.published.count
        XCTAssertEqual(count, 4)
        try await outbox.kick(node: "node-b", now: t0 + 31 * minute)
        count = await transport.published.count
        XCTAssertEqual(count, 5)
        entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.interval, Outbox.firstInterval)
        XCTAssertEqual(entry?.lastSent, t0 + 31 * minute)
        try await outbox.resendDue(now: t0 + 41 * minute)
        count = await transport.published.count
        XCTAssertEqual(count, 6)
    }

    func testAFailingLinkIsRetriedOnlyAfterTheIntervalWhichKeepsDoubling() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        await transport.setFailing(true)
        let outbox = f.outbox(store: store, transport: transport)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        var counts = await outbox.counts
        XCTAssertEqual(counts["publish.failed"], 1)
        try await outbox.resendDue(now: t0 + 9 * minute)
        counts = await outbox.counts
        XCTAssertEqual(counts["publish.failed"], 1)
        try await outbox.resendDue(now: t0 + 10 * minute)
        counts = await outbox.counts
        XCTAssertEqual(counts["publish.failed"], 2)
        var entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.interval, 20 * minute)
        XCTAssertEqual(entry?.lastSent, t0 + 10 * minute)
        XCTAssertEqual(entry?.attempts, 0)
        try await outbox.resendDue(now: t0 + 29 * minute)
        counts = await outbox.counts
        XCTAssertEqual(counts["publish.failed"], 2)
        try await outbox.resendDue(now: t0 + 30 * minute)
        entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.interval, 40 * minute)
    }

    func testAKickOnAFailingLinkResetsTheInterval() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        await transport.setFailing(true)
        let outbox = f.outbox(store: store, transport: transport)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        try await outbox.resendDue(now: t0 + 10 * minute)
        try await outbox.resendDue(now: t0 + 30 * minute)
        try await outbox.kick(node: "node-b", now: t0 + 31 * minute)
        let entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.interval, Outbox.firstInterval)
        XCTAssertEqual(entry?.lastSent, t0 + 31 * minute)
        XCTAssertEqual(entry?.attempts, 0)
    }

    func testAnExpiredEntryOfARevokedNodeCountsAsExpired() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.setRoster(try f.fixture.roster(revoked: ["node-b"]))
        try await outbox.resendDue(now: t0 + TMReceiverRules.defaultLifetimeMs + TMReceiverRules.skewMs + 1)
        let counts = await outbox.counts
        XCTAssertEqual(counts["expired"], 1)
        XCTAssertNil(counts["dropped.revoked"])
    }
}
