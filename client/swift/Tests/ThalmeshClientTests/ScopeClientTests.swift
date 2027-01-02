import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// The loop of `ScopeClient` over a fake transport: pull, file, ack, periodic work, backoff, suspend, stop.
final class ScopeClientTests: XCTestCase {
    /// The envelope ids `node-a` finds in the acks published so far.
    private func ackedIDs(_ f: ScopeClientFixture) async throws -> [Data] {
        let keys = OneKey(key: f.fixture.peer("node-a").epoch)
        let published = await f.transport.published
        return try published.flatMap { message -> [Data] in
            XCTAssertEqual(message.subject, try f.fixture.subject(for: Msg(mailbox: f.fixture.peer("node-a").mailbox)))
            let opened = try Opener.open(try TMEnvelope(serializedBytes: message.payload), keys: keys, roster: f.roster)
            return try TMDeliveryAck(serializedBytes: opened.body.payload).envelopeIds
        }
    }

    func testAPulledEnvelopeIsDeliveredAndTheHubMessageAckedAfterFiling() async throws {
        let f = try ScopeClientFixture()
        let deliveredAtAck = Counter()
        let acks = Counter()
        let sink = f.sink
        await f.transport.enqueue(.success([try f.mail(Msg(unordered: true, id: 1)) {
            for _ in sink.deliveries { deliveredAtAck.increment() }
            acks.increment()
        }]))
        await f.client.start()
        let done = await f.eventually { acks.value == 1 }
        XCTAssertTrue(done)
        XCTAssertEqual(f.sink.deliveries.count, 1)
        XCTAssertEqual(deliveredAtAck.value, 1, "the hub message was acked before the envelope was delivered")
        await f.client.stop()
    }

    func testARefusedEnvelopeIsAckedToTheHubButNotToTheSender() async throws {
        let f = try ScopeClientFixture()
        let acks = Counter()
        let junk = InboundMail(subject: "scope-a.node.x.in", payload: Data([1, 2, 3]), streamSequence: 1, delivered: 1) {
            acks.increment()
        }
        await f.transport.enqueue(.success([junk]))
        await f.client.start()
        let done = await f.eventually { acks.value == 1 }
        XCTAssertTrue(done)
        XCTAssertTrue(f.sink.deliveries.isEmpty)
        await f.client.suspend()
        let published = await f.transport.published
        XCTAssertTrue(published.isEmpty)
    }

    func testAcksAreBatchedAndSentToTheSender() async throws {
        let f = try ScopeClientFixture()
        let mails = try (1...3).map { try f.mail(Msg(unordered: true, id: UInt8($0))) }
        await f.transport.enqueue(.success(mails))
        await f.client.start()
        let delivered = await f.eventually { f.sink.deliveries.count == 3 }
        XCTAssertTrue(delivered)
        var published = await f.transport.published
        XCTAssertTrue(published.isEmpty, "the batch waits for its delay")

        f.clock.advance(AckBatcher.maxDelay)
        let sent = await f.eventually { await f.transport.published.count == 1 }
        XCTAssertTrue(sent)
        published = await f.transport.published
        XCTAssertEqual(published.count, 1, "one sealed ack for the three envelopes")
        let ids = try await ackedIDs(f)
        XCTAssertEqual(Set(ids), Set((1...3).map { Data(repeating: UInt8($0), count: 16) }))
        await f.client.stop()
    }

    func testThePeriodicStepResendsTicksAndReturnsHome() async throws {
        let f = try ScopeClientFixture(timing: ScopeClientTiming(returnHome: 5000))
        await f.transport.enqueue(.success([try f.mail(Msg(seq: 3))]))
        _ = try await f.client.send(
            TMBody.with {
                $0.kind = TMKinds.tabSay
                $0.lane = "chat"
                $0.payload = Data(count: 10)
            }, to: "node-a")
        await f.client.start()
        let held = await f.eventually { await f.transport.count("returnHome") >= 1 }
        XCTAssertTrue(held)
        XCTAssertTrue(f.sink.deliveries.isEmpty, "seq 3 waits for 1 and 2")
        var published = await f.transport.published
        XCTAssertEqual(published.count, 1, "the send; the resend is not due")

        await f.advanceLinked(TMReceiverRules.gapWaitMs + Outbox.firstInterval)
        let moved = await f.eventually { await f.transport.published.count >= 3 }
        XCTAssertTrue(moved, "resendDue republished")
        XCTAssertEqual(f.sink.seqs, [3], "tick gave the gap up")
        published = await f.transport.published
        XCTAssertEqual(published.filter { $0.msgID == published[0].msgID }.count, 2, "a resend keeps the dedup id")
        await f.client.stop()
    }

    func testFetchErrorsBackOffAndTheLinkIsOpenedAgain() async throws {
        let f = try ScopeClientFixture(timing: ScopeClientTiming(backoffFirst: 1000, backoffMax: 3000))
        for _ in 0..<4 {
            await f.transport.enqueue(.failure(ThalmeshClientError.notConnected))
        }
        await f.transport.enqueue(.success([try f.mail(Msg(unordered: true, id: 1))]))
        await f.client.start()
        let delivered = await f.eventually { f.sink.deliveries.count == 1 }
        XCTAssertTrue(delivered)
        XCTAssertEqual(f.sleeps.values.prefix(4), [1000, 2000, 3000, 3000])
        let connects = await f.transport.count("connect")
        XCTAssertGreaterThanOrEqual(connects, 5, "every turn makes sure there is a link")
        await f.client.stop()
    }

    func testAFailingConnectBacksOffToo() async throws {
        let f = try ScopeClientFixture()
        await f.transport.failConnects(2)
        await f.transport.enqueue(.success([try f.mail(Msg(unordered: true, id: 1))]))
        await f.client.start()
        let delivered = await f.eventually { f.sink.deliveries.count == 1 }
        XCTAssertTrue(delivered)
        XCTAssertEqual(f.sleeps.values.prefix(2), [1000, 2000])
        await f.client.stop()
    }

    func testSuspendSendsTheWaitingAcksBeforeItClosesAndResumeContinues() async throws {
        let f = try ScopeClientFixture()
        await f.transport.enqueue(.success([try f.mail(Msg(unordered: true, id: 1))]))
        await f.client.start()
        let delivered = await f.eventually { f.sink.deliveries.count == 1 }
        XCTAssertTrue(delivered)

        await f.client.suspend()
        let events = await f.transport.events
        XCTAssertEqual(events.suffix(3), ["publish", "flush", "close"])
        let ids = try await ackedIDs(f)
        XCTAssertEqual(ids, [Data(repeating: 1, count: 16)])
        let fetches = await f.transport.count("fetch")
        try await Task.sleep(nanoseconds: 100_000_000)
        let later = await f.transport.count("fetch")
        XCTAssertEqual(later, fetches, "a suspended client does not pull")

        await f.client.resume()
        let again = await f.eventually { await f.transport.count("fetch") > fetches }
        XCTAssertTrue(again)
        await f.client.stop()
    }

    func testStopEndsAPullUnderWayPromptly() async throws {
        let f = try ScopeClientFixture()
        await f.transport.setIdleWait(60)
        await f.client.start()
        await f.client.start()
        let pulling = await f.eventually { await f.transport.count("fetch") == 1 }
        XCTAssertTrue(pulling)

        let began = Date()
        await f.client.stop()
        XCTAssertLessThan(Date().timeIntervalSince(began), 2)
        let closes = await f.transport.count("close")
        XCTAssertEqual(closes, 1)
        try await Task.sleep(nanoseconds: 100_000_000)
        let fetches = await f.transport.count("fetch")
        XCTAssertEqual(fetches, 1, "one loop only, and none after stop")
    }

    func testARecoveredStoreIsSurfaced() async throws {
        let directory = try makeTempDirectory()
        let inboxURL = directory.appendingPathComponent("inbox.sqlite")
        let outboxURL = directory.appendingPathComponent("outbox.sqlite")
        try Data(repeating: 0x5A, count: 5000).write(to: inboxURL)
        try Data(repeating: 0x5A, count: 5000).write(to: outboxURL)
        let f = try ScopeClientFixture()
        let transport = f.transport
        let sealer = EnvelopeSealer(node: "node-b", signer: f.fixture.peer("node-b").signer)
        let outbox = Outbox(
            sealer: sealer, roster: f.roster, store: try SQLiteOutboxStore.openRecovering(url: outboxURL),
            transport: transport)
        let receiver = Receiver(
            mailbox: f.fixture.receiver.mailbox, roster: f.roster, keys: f.fixture.keys,
            store: try SQLiteInboxStore.openRecovering(url: inboxURL), sink: f.sink, ackSink: outbox)
        let client = ScopeClient(
            transport: transport, receiver: receiver, outbox: outbox,
            batcher: AckBatcher(sealer: sealer, roster: f.roster, transport: transport))
        XCTAssertEqual(client.recoveredFrom.count, 2)
        XCTAssertTrue(client.recoveredFrom.allSatisfy { $0.lastPathComponent.contains(".corrupt-") })
        XCTAssertTrue(f.client.recoveredFrom.isEmpty)
    }
}
