import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// A kick and a resend of the same entry overlap while the transport is suspended in a publish. Either order
/// of finishing must give the same result: both publishes are counted, and the kick's restart stands.
final class OutboxRaceTests: XCTestCase {
    private let minute: Int64 = 60_000

    func testAKickInsideAResendKeepsItsRestart() async throws {
        let (store, id, outbox, transport) = try await setUp()
        let once = Once()
        await transport.setHook {
            if await once.take() {
                try? await outbox.kick(node: "node-b", now: t0 + 11 * 60_000)
            }
        }
        try await outbox.resendDue(now: t0 + 10 * minute)
        try await assertRestarted(store, id, lastSent: t0 + 11 * minute)
    }

    func testAResendInsideAKickDoesNotOverwriteItsRestart() async throws {
        let (store, id, outbox, transport) = try await setUp()
        let once = Once()
        await transport.setHook {
            if await once.take() {
                try? await outbox.resendDue(now: t0 + 10 * 60_000)
            }
        }
        try await outbox.kick(node: "node-b", now: t0 + 11 * minute)
        try await assertRestarted(store, id, lastSent: t0 + 11 * minute)
    }

    /// The kick's restart wins over the resend's doubling; the interval is not doubled twice either.
    private func assertRestarted(_ store: InMemoryOutboxStore, _ id: Data, lastSent: Int64) async throws {
        let entry = await store.entry(scope: "scope-a", envelopeID: id)
        XCTAssertEqual(entry?.attempts, 3)
        XCTAssertEqual(entry?.interval, Outbox.firstInterval)
        XCTAssertEqual(entry?.lastSent, lastSent)
    }

    private func setUp() async throws -> (InMemoryOutboxStore, Data, Outbox, FakeTransport) {
        let f = try SenderFixture()
        let store = InMemoryOutboxStore()
        let transport = FakeTransport()
        let outbox = f.outbox(store: store, transport: transport)
        let id = try await outbox.send(f.body(), to: "node-b", now: t0)
        return (store, id, outbox, transport)
    }
}

private actor Once {
    private var taken = false

    func take() -> Bool {
        defer { taken = true }
        return !taken
    }
}
