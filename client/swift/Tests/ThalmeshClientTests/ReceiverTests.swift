import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient
@testable import ThalmeshIdentity

/// The receive order, the drop reasons and who gets an ack.
final class ReceiverTests: XCTestCase {
    private func unordered(_ id: UInt8 = 0) -> Msg {
        Msg(unordered: true, id: id)
    }

    func testAnUnorderedMessageIsDeliveredAndAcked() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.seal(unordered())
        let outcome = await h.receive(sealed)
        XCTAssertEqual(outcome.result, .delivered)
        XCTAssertEqual(outcome.ackTo, AckTarget(node: "node-a", envelopeID: sealed.envelopeID))
        XCTAssertEqual(h.sink.deliveries.count, 1)
        XCTAssertEqual(h.sink.deliveries[0].signerNode, "node-a")
        XCTAssertEqual(h.sink.deliveries[0].scope, "scope-a")
    }

    func testAcksAreWantedExactlyForDeliveredHeldDuplicateAndUnknownKind() async throws {
        let h = try ReceiverHarness()
        let first = try h.fixture.seal(unordered())
        let results = [
            await h.receive(first),
            await h.receive(first),
            try await h.send(h.ordered(2)),
            try await h.send(Msg(unordered: true, kind: "future.kind")),
            try await h.send(Msg(unordered: true, sentAt: t0 - 8 * 86_400_000)),
            await h.receiver.receive(payload: Data([1, 2, 3]), subject: first.subject, now: t0),
        ]
        XCTAssertEqual(results.map(\.result), [
            .delivered, .duplicate, .held, .unknownKind, .dropped(.expired), .dropped(.malformed),
        ])
        XCTAssertEqual(results.map { $0.ackTo != nil }, [true, true, true, true, false, false])
        XCTAssertEqual(results.map(\.result.wantsAck), results.map { $0.ackTo != nil })
    }

    func testADuplicateIsReAckedAndNotDeliveredTwice() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.seal(unordered())
        _ = await h.receive(sealed)
        let again = await h.receive(sealed)
        XCTAssertEqual(again.result, .duplicate)
        XCTAssertEqual(again.ackTo?.envelopeID, sealed.envelopeID)
        XCTAssertEqual(h.sink.deliveries.count, 1)
    }

    func testTheOriginIDPlaysNoPartInDedup() async throws {
        let h = try ReceiverHarness()
        let one = try await h.send(Msg(unordered: true, originID: "same"))
        let two = try await h.send(Msg(unordered: true, originID: "same"))
        XCTAssertEqual([one.result, two.result], [.delivered, .delivered])
    }

    func testAnUnknownKindIsFiledAndAckedButNotHandedOver() async throws {
        let h = try ReceiverHarness()
        let outcome = try await h.send(Msg(unordered: true, kind: "future.kind"))
        XCTAssertEqual(outcome.result, .unknownKind)
        XCTAssertNotNil(outcome.ackTo)
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let unsettled = try await h.store.unsettled(scope: "scope-a", after: nil, limit: 10)
        XCTAssertTrue(unsettled.isEmpty, "settled, so a restart does not look at it again")
    }

    func testAnIncomingAckGoesToTheAckSinkAndIsNotAcked() async throws {
        let h = try ReceiverHarness()
        let ids = [Data(repeating: 9, count: 16), Data(repeating: 8, count: 16)]
        let payload = try TMDeliveryAck.with { $0.envelopeIds = ids }.serializedData()
        let outcome = try await h.send(Msg(unordered: true, kind: TMKinds.ack, payload: payload))
        XCTAssertEqual(outcome, ReceiveOutcome(result: .ack))
        XCTAssertEqual(h.acks.calls.count, 1)
        XCTAssertEqual(h.acks.calls[0].ids, ids)
        XCTAssertEqual(h.acks.calls[0].node, "node-a")
        XCTAssertEqual(h.acks.calls[0].scope, "scope-a")
        XCTAssertTrue(h.sink.deliveries.isEmpty)
        let broken = try await h.send(Msg(unordered: true, kind: TMKinds.ack, payload: Data([0xff])))
        XCTAssertEqual(broken.result, .dropped(.malformed))
    }

    func testSchemaIsCheckedBeforeScope() async throws {
        let h = try ReceiverHarness()
        var env = try TMEnvelope(serializedBytes: try h.fixture.seal(unordered()).payload)
        env.header.schemaMajor = 2
        let outcome = await h.receiver.receive(
            payload: try env.serializedData(), subject: "scope-b.node.mbxdeviceb001.in", now: t0)
        XCTAssertEqual(outcome.result, .dropped(.schema))
    }

    func testTheSubjectAndTheHeaderMustNameTheScope() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.seal(unordered())
        let wrong = await h.receiver.receive(
            payload: sealed.payload, subject: "scope-b.node.mbxdeviceb001.in", now: t0)
        XCTAssertEqual(wrong.result, .dropped(.scope))
        var env = try TMEnvelope(serializedBytes: sealed.payload)
        env.header.scope = "scope-b"
        let header = await h.receiver.receive(payload: try env.serializedData(), subject: sealed.subject, now: t0)
        XCTAssertEqual(header.result, .dropped(.scope))
    }

    func testAnEnvelopeThatDoesNotOpenKeepsTheRuleItBroke() async throws {
        let h = try ReceiverHarness()
        var env = try TMEnvelope(serializedBytes: try h.fixture.seal(unordered()).payload)
        env.payload.ciphertext[0] ^= 1
        let tampered = await h.receiver.receive(
            payload: try env.serializedData(), subject: try h.fixture.subject(for: unordered()), now: t0)
        XCTAssertEqual(rule(tampered), 3)

        let stranger = SoftwareSigner()
        let unknown = await h.receive(try h.fixture.seal(unordered(), signedBy: stranger))
        XCTAssertEqual(rule(unknown), 4)

        let borrowed = await h.receive(try h.fixture.seal(unordered(), signedBy: h.fixture.peer("node-c").signer))
        XCTAssertEqual(rule(borrowed), 5)

        let doctored = await h.receive(try h.fixture.sealUnchecked(unordered()) { $0.once = true })
        XCTAssertEqual(rule(doctored), 6)
        XCTAssertTrue(h.sink.deliveries.isEmpty)
    }

    func testRulesOneAndTwoKeepTheirOwnReasons() {
        XCTAssertEqual(DropReason(rule: RuleError(rule: 1, message: "x")), .schema)
        XCTAssertEqual(DropReason(rule: RuleError(rule: 2, message: "x")), .scope)
        for number in 3...6 {
            let error = RuleError(rule: number, message: "x")
            XCTAssertEqual(DropReason(rule: error), .open(error))
        }
    }

    func testTheDestinationMustBeThisNodesMailboxOrOneOfItsRoles() async throws {
        let h = try ReceiverHarness()
        let other = try await h.send(Msg(unordered: true, mailbox: "mbxdevicec001"))
        let notMyRole = try await h.send(Msg(unordered: true, role: "hub"))
        let mine = try await h.send(Msg(unordered: true, role: "assistant"))
        let body = h.fixture.body(unordered())
        let env = try Sealer.seal(
            body: try body.serializedData(), recipients: [h.recipient],
            signer: h.fixture.peer("node-a").signer)
        let moved = await h.receiver.receive(
            payload: try env.serializedData(), subject: "scope-a.node.mbxdevicec001.in", now: t0)
        XCTAssertEqual(
            [other.result, notMyRole.result, mine.result, moved.result],
            [.dropped(.destination), .dropped(.destination), .delivered, .dropped(.destination)])
    }

    func testANegativeSentAtIsDroppedBeforeExpiryIsLookedAt() async throws {
        let h = try ReceiverHarness()
        let sealed = try h.fixture.sealUnchecked(Msg(unordered: true, sentAt: -5))
        let outcome = await h.receive(sealed)
        XCTAssertEqual(outcome.result, .dropped(.sentAt))
    }

    func testAnAbsurdSeqIsRefusedAndDoesNotEndTheLane() async throws {
        let h = try ReceiverHarness()
        let edge = try await h.send(h.ordered(ReceiverLimits.maxSeq))
        let past = try await h.send(h.ordered(ReceiverLimits.maxSeq + 1))
        let first = try await h.send(h.ordered(1))
        XCTAssertEqual([edge.result, past.result, first.result], [.held, .dropped(.seq), .delivered])
        XCTAssertEqual(h.sink.seqs, [1])
    }

    func testAStoreFailureDropsTheMessageWithoutAnAck() async throws {
        let h = try ReceiverHarness()
        await h.store.set(failFile: true)
        let sealed = try h.fixture.seal(unordered())
        let failed = await h.receive(sealed)
        XCTAssertEqual(failed.result, .dropped(.store))
        XCTAssertNil(failed.ackTo)
        await h.store.set(failFile: false)
        let again = await h.receive(sealed)
        XCTAssertEqual(again.result, .delivered)
        let counts = await h.receiver.counts
        XCTAssertEqual(counts["store.failed"], 1)
        XCTAssertEqual(counts["dropped.store"], 1)
        XCTAssertEqual(counts["delivered"], 1)
    }

    private func rule(_ outcome: ReceiveOutcome) -> Int? {
        if case .dropped(.open(let error)) = outcome.result {
            return error.rule
        }
        return nil
    }
}
