import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// Sending while offline, republishing after a reconnect, the order of start/stop/suspend/resume, and a
/// roster swap that revokes a sender.
final class ScopeClientLifecycleTests: XCTestCase {
    private let chat = TMBody.with {
        $0.kind = TMKinds.tabSay
        $0.lane = "chat"
        $0.payload = Data(count: 10)
    }

    func testASendWithoutALinkIsFiledAndReturnsNormally() async throws {
        let f = try ScopeClientFixture()
        await f.transport.failConnects(1)
        let id = try await f.client.send(chat, to: "node-a")
        let entries = try await f.outbox.store.entries(scope: "scope-a")
        XCTAssertEqual(entries.map(\.envelopeID), [id])
        let connects = await f.transport.count("connect")
        XCTAssertEqual(connects, 1, "send tried to connect")

        await f.client.start()
        let republished = await f.eventually { await f.transport.published.count == 2 }
        XCTAssertTrue(republished, "the loop kicked the queued entry as soon as it had a link")
        await f.client.stop()
    }

    func testAMessageTheLoopSentWhileSendConnectsIsNotPublishedTwice() async throws {
        let f = try ScopeClientFixture()
        let outbox = f.outbox
        let clock = f.clock
        await f.transport.setConnectHook { try? await outbox.kickAll(now: clock.now()) }
        _ = try await f.client.send(chat, to: "node-a")
        let published = await f.transport.published
        XCTAssertEqual(published.count, 1)
    }

    func testAMessageThatNeverLeftGoesOutWhenANewClientStarts() async throws {
        let store = InMemoryOutboxStore()
        let killed = try ScopeClientFixture(outboxStore: store)
        await killed.transport.failConnects(1)
        await killed.transport.setFailing(true)
        let id = try await killed.client.send(chat, to: "node-a")

        let f = try ScopeClientFixture(outboxStore: store)
        await f.client.start()
        let sent = await f.eventually { await f.transport.published.count == 1 }
        XCTAssertTrue(sent, "it must not wait for the resend interval")
        let published = await f.transport.published
        XCTAssertEqual(published.first?.msgID, id.lowerHex)
        try await Task.sleep(nanoseconds: 100_000_000)
        let later = await f.transport.published.count
        XCTAssertEqual(later, 1, "once per start")
        await f.client.stop()
    }

    func testAMessageToANodeRevokedDuringTheConnectIsNotPublished() async throws {
        let f = try ScopeClientFixture()
        let outbox = f.outbox
        let revoked = try f.fixture.roster(revoked: ["node-a"])
        await f.transport.setConnectHook { await outbox.setRoster(revoked) }
        XCTAssertNil(revoked.node("node-a"))
        _ = try await f.client.send(chat, to: "node-a")
        let published = await f.transport.published
        XCTAssertTrue(published.isEmpty)
    }

    func testAStoreThatFailsAfterFilingDoesNotMakeSendThrow() async throws {
        let store = DyingOutboxStore()
        let f = try ScopeClientFixture(outboxStore: store)
        await store.allowWrites(2)  // the seq and the put
        let id = try await f.client.send(chat, to: "node-a")
        let filed = await store.inner.entry(scope: "scope-a", envelopeID: id)
        XCTAssertNotNil(filed)
        let counts = await f.outbox.counts
        XCTAssertEqual(counts["store.failed"], 1)
    }

    func testAReconnectRepublishesQueuedEntriesAtOnce() async throws {
        let f = try ScopeClientFixture()
        _ = try await f.client.send(chat, to: "node-a")
        var published = await f.transport.published
        XCTAssertEqual(published.count, 1)

        await f.transport.enqueue(.failure(ThalmeshClientError.notConnected))
        await f.client.start()
        let kicked = await f.eventually { await f.transport.published.count == 2 }
        XCTAssertTrue(kicked, "no resend was due: this is the kick")
        published = await f.transport.published
        XCTAssertEqual(published[0].msgID, published[1].msgID)
        try await Task.sleep(nanoseconds: 100_000_000)
        let later = await f.transport.published.count
        XCTAssertEqual(later, 2, "once per reconnect")
        await f.client.stop()
    }

    func testASuspendInProgressHoldsBackAResume() async throws {
        let f = try ScopeClientFixture()
        let (gate, opener) = AsyncStream<Void>.makeStream()
        let inFlush = Counter()
        await f.transport.setFlushHook {
            inFlush.increment()
            for await _ in gate {
                return
            }
        }
        await f.client.start()
        let pulling = await f.eventually { await f.transport.count("fetch") >= 1 }
        XCTAssertTrue(pulling)

        let suspending = Task { await f.client.suspend() }
        let flushing = await f.eventually { inFlush.value == 1 }
        XCTAssertTrue(flushing)
        let resuming = Task { await f.client.resume() }
        try await Task.sleep(nanoseconds: 100_000_000)
        var events = await f.transport.events
        XCTAssertEqual(events.last, "flush", "the resume did not start a loop while the suspend was closing")

        opener.yield()
        await suspending.value
        await resuming.value
        let flushAt = try XCTUnwrap(events.firstIndex(of: "flush"))
        let fetches = await f.transport.count("fetch")
        let again = await f.eventually { await f.transport.count("fetch") > fetches }
        XCTAssertTrue(again, "the resume started the loop after the suspend finished")
        events = await f.transport.events
        XCTAssertEqual(events.dropFirst(flushAt + 1).first, "close")
        XCTAssertEqual(events.filter { $0 == "close" }.count, 1)
        await f.client.stop()
    }

    func testARosterThatRevokesTheSenderStopsDeliveryOfHeldAndNewEnvelopes() async throws {
        let f = try ScopeClientFixture()
        await f.transport.enqueue(.success([try f.mail(Msg(seq: 2, id: 1))]))
        await f.client.start()
        let held = await f.eventually { await f.client.receiver.counts["held"] == 1 }
        XCTAssertTrue(held)

        await f.client.setRoster(try f.fixture.roster(revoked: ["node-a"]))
        await f.transport.enqueue(.success([try f.mail(Msg(unordered: true, id: 2))]))
        let refused = await f.eventually { await f.client.receiver.counts["dropped.open"] == 1 }
        XCTAssertTrue(refused, "the new envelope of the revoked signer was refused")
        await f.advanceLinked(TMReceiverRules.gapWaitMs)
        let released = await f.eventually { await f.client.receiver.counts["released.revoked"] == 1 }
        XCTAssertTrue(released)
        XCTAssertTrue(f.sink.deliveries.isEmpty)
        await f.client.stop()
    }
}
