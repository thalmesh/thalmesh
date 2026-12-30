import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// A destination can be missing from the verified roster without being revoked. Its messages wait for it then,
/// until they expire.
final class OutboxMissingNodeTests: XCTestCase {
    private let minute: Int64 = 60_000

    /// Two records that enrol node-b at the same time make both invalid (rule N4) until one is replaced.
    func testMailWaitsWhileTwoRecordsOfItsNodeConflict() async throws {
        let f = try SenderFixture()
        var other = f.fixture.node(f.fixture.receiver, index: 1)
        other.mailbox = "mbxdeviceb002"
        let conflict = try RosterRecord.sign(signer: f.fixture.admin, type: .node, message: other)
        try await assertMailWaits(f, during: try f.fixture.roster(extra: [conflict]))
    }

    /// The admin that signed node-b is revoked, and another has yet to sign the node again.
    func testMailWaitsUntilAnotherAdminSignsItsNodeAgain() async throws {
        let f = try SenderFixture()
        let revocation = try RosterRecord.sign(
            signer: f.fixture.root, type: .revocation, message: TMRevocationRecord.with {
                $0.scope = f.fixture.scope
                $0.keyID = f.fixture.admin.publicKey.keyID.bytes
            })
        try await assertMailWaits(f, during: try f.fixture.roster(extra: [revocation]))
    }

    func testTheWaitEndsWhenTheMessageExpires() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.setRoster(empty(f))
        let end = t0 + TMReceiverRules.defaultLifetimeMs + TMReceiverRules.skewMs
        try await outbox.resendDue(now: end)
        let waiting = await store.entries(scope: "scope-a").count
        XCTAssertEqual(waiting, 1)
        try await outbox.resendDue(now: end + 1)
        let left = await store.entries(scope: "scope-a").count
        let counts = await outbox.counts
        XCTAssertEqual(left, 0)
        XCTAssertEqual(counts["expired"], 1)
    }

    /// The revocation comes after the node left for another reason, or while the app was closed.
    func testAWaitingMessageIsDroppedOnceItsNodeIsRevoked() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let outbox = f.outbox(store: store, transport: FakeTransport())
        try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.setRoster(empty(f))
        try await outbox.resendDue(now: t0 + minute)
        await outbox.setRoster(try f.fixture.roster(revoked: ["node-b"]))
        try await outbox.resendDue(now: t0 + 2 * minute)
        let left = await store.entries(scope: "scope-a").count
        let counts = await outbox.counts
        XCTAssertEqual(left, 0)
        XCTAssertEqual(counts["dropped.revoked"], 1)
    }

    /// An older version filed no key, so nothing can tell a revoked node from a missing one.
    func testAnEntryWithoutTheNodesKeyWaitsAlsoWhenTheNodeIsRevoked() async throws {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        try await store.put(outboxTestEntry(1, lastSent: t0, nodeKeyID: nil, deadline: t0 + 60 * minute))
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        await outbox.setRoster(try f.fixture.roster(revoked: ["node-b"]))
        try await outbox.resendDue(now: t0 + 30 * minute)
        let left = await store.entries(scope: "scope-a").count
        let published = await transport.published.count
        XCTAssertEqual(left, 1)
        XCTAssertEqual(published, 0)
    }

    /// Sends to node-b, swaps in `roster`, which lacks it, and expects the message to stay without being sent,
    /// and to go out again once node-b is back.
    private func assertMailWaits(
        _ f: SenderFixture, during roster: Roster, file: StaticString = #filePath, line: UInt = #line
    ) async throws {
        XCTAssertNil(roster.node("node-b"), "the roster of the test still has the node", file: file, line: line)
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        try await outbox.send(f.body(), to: "node-b", now: t0)
        await outbox.setRoster(roster)
        try await outbox.resendDue(now: t0 + 30 * minute)
        try await outbox.kickAll(now: t0 + 30 * minute)
        let kept = await store.entries(scope: "scope-a").count
        var published = await transport.published
        XCTAssertEqual(kept, 1, file: file, line: line)
        XCTAssertEqual(published.count, 1, "nothing goes out while the node is missing", file: file, line: line)
        await outbox.setRoster(f.roster)
        try await outbox.resendDue(now: t0 + 31 * minute)
        published = await transport.published
        XCTAssertEqual(published.count, 2, file: file, line: line)
        XCTAssertEqual(published.first?.payload, published.last?.payload, file: file, line: line)
    }

    /// The scope before any record arrived: no nodes and no revocations.
    private func empty(_ f: SenderFixture) -> Roster {
        Roster.load(
            root: RootKey(scope: f.fixture.scope, publicKey: f.fixture.root.publicKey), records: [], now: t0
        ).roster
    }
}
