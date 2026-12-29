import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// `node-b` acking envelopes of `node-a`.
final class AckBatcherTests: XCTestCase {
    private func make(_ transport: FakeTransport) throws -> (AckBatcher, SenderFixture) {
        let f = try SenderFixture()
        let sealer = EnvelopeSealer(node: "node-b", signer: f.fixture.peer("node-b").signer)
        return (AckBatcher(sealer: sealer, roster: f.roster, transport: transport), f)
    }

    private func id(_ n: Int) -> Data {
        Data(repeating: 0, count: 8) + withUnsafeBytes(of: UInt64(n).bigEndian) { Data($0) }
    }

    /// The acks `node-a` gets: the ids in each published envelope, opened with node-a's key.
    private func idsSent(_ transport: FakeTransport, _ f: SenderFixture) async throws -> [[Data]] {
        let keys = OneKey(key: f.fixture.peer("node-a").epoch)
        return try await transport.published.map {
            let opened = try Opener.open(try TMEnvelope(serializedBytes: $0.payload), keys: keys, roster: f.roster)
            XCTAssertEqual(opened.body.kind, TMKinds.ack)
            XCTAssertEqual(opened.body.lane, "ack")
            XCTAssertTrue(opened.body.unordered)
            XCTAssertEqual(opened.body.seq, 0)
            XCTAssertEqual(opened.signerNode, "node-b")
            return try TMDeliveryAck(serializedBytes: opened.body.payload).envelopeIds
        }
    }

    func testAnAckIsSealedToTheSenderNode() async throws {
        let transport = FakeTransport()
        let (batcher, f) = try make(transport)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(1)), now: t0)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(2)), now: t0)
        await batcher.flushAll(now: t0)
        let sent = try await idsSent(transport, f)
        XCTAssertEqual(sent, [[id(1), id(2)]])
        let published = await transport.published
        XCTAssertEqual(published[0].subject, "scope-a.node." + f.fixture.peer("node-a").mailbox + ".in")
    }

    func testRepeatedIdsAreKeptOnce() async throws {
        let transport = FakeTransport()
        let (batcher, f) = try make(transport)
        for _ in 0..<3 {
            await batcher.add(AckTarget(node: "node-a", envelopeID: id(1)), now: t0)
        }
        await batcher.flushAll(now: t0)
        let sent = try await idsSent(transport, f)
        XCTAssertEqual(sent, [[id(1)]])
    }

    func testABatchGoesOutWithinTwoSeconds() async throws {
        let transport = FakeTransport()
        let (batcher, _) = try make(transport)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(1)), now: t0)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(2)), now: t0 + 1500)
        await batcher.flushDue(now: t0 + 1999)
        var count = await transport.published.count
        XCTAssertEqual(count, 0)
        await batcher.flushDue(now: t0 + 2000)
        count = await transport.published.count
        XCTAssertEqual(count, 1)
        await batcher.flushDue(now: t0 + 9000)
        count = await transport.published.count
        XCTAssertEqual(count, 1)
    }

    func testABatchRestartedDuringAFlushIsNotFlushedEarly() async throws {
        let transport = FakeTransport()
        let f = try SenderFixture()
        let roster = try f.fixture.roster(publishing: ["node-a", "node-c"])
        let sealer = EnvelopeSealer(node: "node-b", signer: f.fixture.peer("node-b").signer)
        let batcher = AckBatcher(sealer: sealer, roster: roster, transport: transport)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(1)), now: t0)
        await batcher.add(AckTarget(node: "node-c", envelopeID: id(2)), now: t0)
        // While the first batch is published, the other one goes out and a fresh id starts a new batch.
        let once = AckOnce()
        await transport.setHook {
            if await once.take() {
                await batcher.flushAll(now: t0 + 1999)
                await batcher.add(AckTarget(node: "node-a", envelopeID: self.id(3)), now: t0 + 1999)
                await batcher.add(AckTarget(node: "node-c", envelopeID: self.id(4)), now: t0 + 1999)
            }
        }
        await batcher.flushDue(now: t0 + 2000)
        let count = await transport.published.count
        XCTAssertEqual(count, 2)
    }

    func testAFullBatchOf256GoesOutAtOnce() async throws {
        let transport = FakeTransport()
        let (batcher, f) = try make(transport)
        for n in 0..<255 {
            await batcher.add(AckTarget(node: "node-a", envelopeID: id(n)), now: t0)
        }
        var count = await transport.published.count
        XCTAssertEqual(count, 0)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(255)), now: t0)
        count = await transport.published.count
        XCTAssertEqual(count, 1)
        let sent = try await idsSent(transport, f)
        XCTAssertEqual(sent.first?.count, 256)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(256)), now: t0)
        await batcher.flushAll(now: t0)
        let after = try await idsSent(transport, f)
        XCTAssertEqual(after.map(\.count), [256, 1])
    }

    func testAFailedPublishOnlyCounts() async throws {
        let transport = FakeTransport()
        await transport.setFailing(true)
        let (batcher, _) = try make(transport)
        await batcher.add(AckTarget(node: "node-a", envelopeID: id(1)), now: t0)
        await batcher.flushAll(now: t0)
        await batcher.flushAll(now: t0 + 5000)
        let counts = await batcher.counts
        XCTAssertEqual(counts["failed"], 1)
        XCTAssertNil(counts["sent"])
    }
}

private actor AckOnce {
    private var taken = false

    func take() -> Bool {
        defer { taken = true }
        return !taken
    }
}
