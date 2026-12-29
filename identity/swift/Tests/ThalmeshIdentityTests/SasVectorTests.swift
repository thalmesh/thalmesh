import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

private struct SASFile: Decodable {
    struct Pairing: Decodable {
        let request: String
        let commitment: String
        let approverNonce: String
        let rootKeyId: String
        let adminKeyId: String
        let challenge: String
        let sas: String
    }
    struct Reveal: Decodable {
        let name: String
        let commitment: String
        let request: String
        let valid: Bool
    }
    struct SecondChallenge: Decodable {
        let request: String
        let first: String
        let second: String
    }
    struct Hub: Decodable {
        let nodeId: String
        let hubLeafUrls: [String]
    }
    struct Bundle: Decodable {
        let name: String
        let request: String
        let challenge: String
        let bundle: String
        let nowUnixMs: Int64
        let valid: Bool
        let hubs: [Hub]?
    }
    let pairings: [Pairing]
    let reveals: [Reveal]
    let secondChallenges: [SecondChallenge]
    let bundles: [Bundle]
}

final class SasVectorTests: XCTestCase {
    private func vectors() throws -> SASFile {
        try VectorFiles.load("sas/sas.json", as: SASFile.self)
    }

    func testCommitmentAndSAS() throws {
        for p in try vectors().pairings {
            let request = try TMJoinRequest(serializedBytes: hex(p.request))
            var join = try Join(request: request)
            XCTAssertEqual(join.raw.hexString, p.request, "R re-encodes to the transferred bytes")
            XCTAssertEqual(join.commitment.hexString, p.commitment)
            let ch = try TMJoinChallenge(serializedBytes: hex(p.challenge))
            XCTAssertEqual(ch.approverNonce.hexString, p.approverNonce)
            XCTAssertEqual(ch.rootKeyID.hexString, p.rootKeyId)
            XCTAssertEqual(ch.adminKeyID.hexString, p.adminKeyId)
            let revealed = try join.reveal(challenge: ch)
            XCTAssertEqual(revealed.sas, p.sas)
            XCTAssertEqual(revealed.request.hexString, p.request)
            XCTAssertEqual(PairingCode.sas(request: hex(p.request), challenge: ch), p.sas)
        }
    }

    func testApproverFinish() throws {
        let file = try vectors()
        let p = try XCTUnwrap(file.pairings.first)
        let ch = try TMJoinChallenge(serializedBytes: hex(p.challenge))
        let approval = Approval(commitment: hex(p.commitment), challenge: ch)
        let done = try approval.finish(reveal: hex(p.request))
        XCTAssertEqual(done.sas, p.sas)
        for r in file.reveals {
            let a = Approval(commitment: hex(r.commitment), challenge: ch)
            XCTAssertEqual((try? a.finish(reveal: hex(r.request))) != nil, r.valid, r.name)
        }
    }

    func testSecondChallengeIsRefused() throws {
        let cases = try vectors().secondChallenges
        XCTAssertFalse(cases.isEmpty)
        for c in cases {
            var join = try Join(request: TMJoinRequest(serializedBytes: hex(c.request)))
            let first = try TMJoinChallenge(serializedBytes: hex(c.first))
            let second = try TMJoinChallenge(serializedBytes: hex(c.second))
            _ = try join.reveal(challenge: first)
            XCTAssertThrowsError(try join.reveal(challenge: second))
            _ = try join.reveal(challenge: first)
            // A restart: the stored challenge is the one that counts.
            var resumed = try Join(request: join.request, challenge: join.challenge)
            XCTAssertThrowsError(try resumed.reveal(challenge: second))
            _ = try resumed.reveal(challenge: first)
        }
    }

    func testBundles() throws {
        let bundles = try vectors().bundles
        XCTAssertFalse(bundles.isEmpty)
        for b in bundles {
            var join = try Join(request: TMJoinRequest(serializedBytes: hex(b.request)))
            _ = try join.reveal(challenge: TMJoinChallenge(serializedBytes: hex(b.challenge)))
            let bundle = try TMSignedJoinBundle(serializedBytes: hex(b.bundle))
            let joined = try? join.complete(bundle, now: b.nowUnixMs)
            XCTAssertEqual(joined != nil, b.valid, b.name)
            if let joined, let want = b.hubs {
                XCTAssertEqual(joined.hubs.map(\.record.nodeID), want.map(\.nodeId), b.name)
                XCTAssertEqual(joined.hubs.map(\.record.hubLeafUrls), want.map(\.hubLeafUrls), b.name)
            }
        }
    }

    func testCompleteBeforeRevealIsRefused() throws {
        let b = try XCTUnwrap(try vectors().bundles.first { $0.valid })
        let join = try Join(request: TMJoinRequest(serializedBytes: hex(b.request)))
        let bundle = try TMSignedJoinBundle(serializedBytes: hex(b.bundle))
        XCTAssertThrowsError(try join.complete(bundle, now: b.nowUnixMs))
    }
}
