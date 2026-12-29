import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// When `ScopeClient` acks the hub message: not while a local failure kept the envelope from being filed.
final class ScopeClientAckTests: XCTestCase {
    /// Runs a client over `inbox` with one pulled message (delivered `delivered` times) until `until` holds,
    /// then stops it. Returns the fixture and how often the hub message was acked.
    private func run(
        inbox: TestInboxStore, delivered: UInt64 = 1, timing: ScopeClientTiming = ScopeClientTiming(),
        until: (ScopeClientFixture) async -> Bool
    ) async throws -> (ScopeClientFixture, Int) {
        let f = try ScopeClientFixture(timing: timing, inbox: inbox)
        let acks = Counter()
        await f.transport.enqueue(.success([try f.mail(Msg(unordered: true, id: 1), delivered: delivered) {
            acks.increment()
        }]))
        await f.client.start()
        let reached = await f.eventually { await until(f) }
        XCTAssertTrue(reached)
        try await Task.sleep(nanoseconds: 50_000_000)
        await f.client.stop()
        return (f, acks.value)
    }

    private func dropped(_ f: ScopeClientFixture, _ name: String) async -> Bool {
        await f.client.receiver.counts[name] == 1
    }

    func testAnInboxThatCannotBeRestoredLeavesTheHubMessageUnacked() async throws {
        let inbox = TestInboxStore()
        await inbox.set(unsettledFailures: 1)
        let (f, acks) = try await run(inbox: inbox) { await self.dropped($0, "dropped.restore") }
        XCTAssertEqual(acks, 0)
        XCTAssertTrue(f.sink.deliveries.isEmpty)
    }

    func testAStoreThatCannotFileLeavesTheHubMessageUnacked() async throws {
        let inbox = TestInboxStore()
        await inbox.set(failFile: true)
        let (f, acks) = try await run(inbox: inbox) { await self.dropped($0, "dropped.store") }
        XCTAssertEqual(acks, 0)
        XCTAssertTrue(f.sink.deliveries.isEmpty)
        let counts = await f.client.counts
        XCTAssertNil(counts["redelivery.capped"])
    }

    func testAMessageDeliveredTheCapTimesIsAckedAndCounted() async throws {
        let inbox = TestInboxStore()
        await inbox.set(failFile: true)
        let timing = ScopeClientTiming(maxRedeliveries: 5)
        let (f, acks) = try await run(inbox: inbox, delivered: 5, timing: timing) {
            await $0.client.counts["redelivery.capped"] == 1
        }
        XCTAssertEqual(acks, 1)
        XCTAssertTrue(f.sink.deliveries.isEmpty)
        let (_, below) = try await run(inbox: inbox, delivered: 4, timing: timing) {
            await self.dropped($0, "dropped.store")
        }
        XCTAssertEqual(below, 0)
    }

    func testAPermanentRefusalIsAckedAtOnce() async throws {
        let f = try ScopeClientFixture()
        let acks = Counter()
        let junk = InboundMail(subject: "scope-a.node.x.in", payload: Data([1, 2, 3]), streamSequence: 1, delivered: 1) {
            acks.increment()
        }
        await f.transport.enqueue(.success([junk]))
        await f.client.start()
        let acked = await f.eventually { acks.value == 1 }
        XCTAssertTrue(acked)
        await f.client.stop()
    }
}
