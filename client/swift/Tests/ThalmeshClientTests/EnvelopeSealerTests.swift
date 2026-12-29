import Foundation
import ThalmeshIdentity
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

final class EnvelopeSealerTests: XCTestCase {
    func testStampsTheFieldsAndTheReceiverOpensIt() throws {
        let f = try SenderFixture()
        let sealed = try f.sealer.seal(f.body(), to: "node-b", seq: 3, now: t0, roster: f.roster)
        let opened = try f.open(sealed.payload)
        let body = opened.body
        XCTAssertEqual(opened.signerNode, "node-a")
        XCTAssertEqual(body.envelopeID, sealed.envelopeID)
        XCTAssertEqual(body.envelopeID.count, 16)
        XCTAssertEqual(body.scope, "scope-a")
        XCTAssertEqual(body.destination.mailbox, f.fixture.receiver.mailbox)
        XCTAssertEqual(body.node, "node-a")
        XCTAssertEqual(body.seq, 3)
        XCTAssertEqual(body.sentAtUnixMs, t0)
        XCTAssertEqual(sealed.subject, "scope-a.node." + f.fixture.receiver.mailbox + ".in")
        XCTAssertEqual(sealed.deadline, t0 + TMReceiverRules.defaultLifetimeMs)
        XCTAssertEqual(sealed.messageID.count, 32)
    }

    func testEveryEnvelopeGetsAFreshId() throws {
        let f = try SenderFixture()
        let a = try f.sealer.seal(f.body(), to: "node-b", seq: 1, now: t0, roster: f.roster)
        let b = try f.sealer.seal(f.body(), to: "node-b", seq: 2, now: t0, roster: f.roster)
        XCTAssertNotEqual(a.envelopeID, b.envelopeID)
    }

    func testAnUnorderedBodyGetsSeqZero() throws {
        let f = try SenderFixture()
        let sealed = try f.sealer.seal(f.body(unordered: true), to: "node-b", seq: 9, now: t0, roster: f.roster)
        XCTAssertEqual(try f.open(sealed.payload).body.seq, 0)
    }

    func testRefusesAnUnknownNode() throws {
        let f = try SenderFixture()
        XCTAssertThrowsError(try f.sealer.seal(f.body(), to: "node-x", seq: 1, now: t0, roster: f.roster)) {
            XCTAssertEqual($0 as? SendError, .unknownNode("node-x"))
        }
    }

    func testRefusesANodeWithoutAnEpochKey() throws {
        let f = try SenderFixture()
        let bare = try f.fixture.roster()
        XCTAssertThrowsError(try f.sealer.seal(f.body(), to: "node-c", seq: 1, now: t0, roster: bare)) {
            XCTAssertEqual($0 as? SendError, .noEpochKey("node-c"))
        }
    }

    func testRefusesAPreStampedBody() throws {
        let f = try SenderFixture()
        var stamped = [f.body(), f.body(), f.body()]
        stamped[0].envelopeID = Data(count: 16)
        stamped[1].seq = 1
        stamped[2].node = "node-a"
        for body in stamped {
            XCTAssertThrowsError(try f.sealer.seal(body, to: "node-b", seq: 1, now: t0, roster: f.roster)) {
                XCTAssertEqual($0 as? SendError, .stampedField)
            }
        }
    }

    func testRefusesABadBody() throws {
        let f = try SenderFixture()
        let bad = [
            f.body(lane: ""),
            f.body(kind: "Bad Kind"),
            f.body(kind: ""),
            f.body(expiresAt: t0 + 8 * 24 * 60 * 60 * 1000),
            f.body(expiresAt: t0 - 1),
        ]
        for body in bad {
            XCTAssertThrowsError(try f.sealer.seal(body, to: "node-b", seq: 1, now: t0, roster: f.roster)) {
                guard case .badBody = $0 as? SendError else {
                    return XCTFail("\($0)")
                }
            }
        }
        // The identity library's sender rules: sent_at must be above 0, and an ordered lane starts at 1.
        XCTAssertThrowsError(try f.sealer.seal(f.body(), to: "node-b", seq: 1, now: 0, roster: f.roster))
        XCTAssertThrowsError(try f.sealer.seal(f.body(), to: "node-b", seq: 0, now: t0, roster: f.roster))
    }

    func testCheckRunsTheChecksWithoutSealing() throws {
        let f = try SenderFixture()
        XCTAssertNoThrow(try f.sealer.check(f.body(), to: "node-b", roster: f.roster))
        XCTAssertThrowsError(try f.sealer.check(f.body(), to: "node-x", roster: f.roster))
    }
}
