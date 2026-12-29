import CryptoKit
import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshIdentity

final class ApproverTests: XCTestCase {
    private struct BundleFile: Decodable {
        struct Bundle: Decodable {
            let name: String
            let bundle: String
            let valid: Bool
        }
        let bundles: [Bundle]
    }

    /// Swift's builder lays out the vector's good bundle byte for byte, from
    /// the same records: Go and Swift serialize JoinBundle identically.
    func testBundleBytesMatchGo() throws {
        let file = try VectorFiles.load("sas/sas.json", as: BundleFile.self)
        let good = try XCTUnwrap(file.bundles.first { $0.valid })
        let signed = try TMSignedJoinBundle(serializedBytes: hex(good.bundle))
        let b = try TMJoinBundle(serializedBytes: signed.bundle)
        let records = [b.scopeRecord] + b.adminRecords + b.hubRecords
        let rebuilt = ApproverRecords.joinBundle(
            root: try IdentityPublicKey(sec1: b.rootPublicKey), node: b.nodeRecord, records: records, caHint: b.caCertPathHint)
        XCTAssertEqual(try rebuilt.serializedData(), signed.bundle)
    }

    func testFullPairingWithASwiftApprover() throws {
        let scope = try TestScope()
        var join = try Join.new(request: try deviceRequest(node: "node-s"))
        let approval = try Approval.begin(commitment: join.commitment, root: scope.root.publicKey.keyID, admin: scope.admin.publicKey.keyID)
        let (r, deviceCode) = try join.reveal(challenge: approval.challenge)
        let (q, approverCode) = try approval.finish(reveal: r)
        XCTAssertEqual(deviceCode, approverCode)
        XCTAssertNil(try ApproverRecords.checkRequest(q, roster: scope.roster(), reEnrol: false))
        let node = try ApproverRecords.nodeRecord(admin: scope.admin, request: q, grant: Grant(enrolledAtUnixMs: 1))
        let sb = try ApproverRecords.bundle(admin: scope.admin, root: scope.root.publicKey, node: node, records: scope.records, caHint: "")
        let joined = try join.complete(sb, now: 2)
        XCTAssertEqual(joined.node.record.nodeID, "node-s")
        XCTAssertEqual(joined.hubs.map(\.record.nodeID), ["hub-a"])
    }

    func testCheckRequestRefusals() throws {
        let scope = try TestScope()
        var q = try deviceRequest(node: "hub-a")
        XCTAssertThrowsError(try ApproverRecords.checkRequest(q, roster: scope.roster(), reEnrol: false)) {
            XCTAssertEqual($0 as? ApprovalRefused, .nodeExists)
        }
        let old = try XCTUnwrap(try ApproverRecords.checkRequest(q, roster: scope.roster(), reEnrol: true))
        let rv = try ApproverRecords.reEnrolRevocation(admin: scope.admin, old: old, atUnixMs: 5)
        XCTAssertTrue(try scope.roster(extra: [rv]).isRevoked(old.keyID))
        q.scope = "scope-b"
        XCTAssertThrowsError(try ApproverRecords.checkRequest(q, roster: scope.roster(), reEnrol: false)) {
            XCTAssertEqual($0 as? ApprovalRefused, .otherScope)
        }
    }

    func testMailbox() throws {
        XCTAssertEqual(Mailbox.base32(Array("foobar".utf8)), "mzxw6ytboi") // RFC 4648 section 10
        let m = try Mailbox.generate()
        XCTAssertEqual(m.count, 20)
        XCTAssertNotNil(m.range(of: "^[a-z2-7]{20}$", options: .regularExpression))
        XCTAssertNotEqual(m, try Mailbox.generate())
    }

    /// From the review probe: a request copying a hub's peer user is refused.
    func testCopiedPeerUserRefused() throws {
        let root = SoftwareSigner()
        let admin = SoftwareSigner()
        let hub = SoftwareSigner()
        let peer = "U" + String(repeating: "P", count: 55)
        let records = [
            try RosterRecord.sign(signer: root, type: .admin, message: TMAdminRecord.with {
                $0.scope = "scope-a"
                $0.adminPublicKey = admin.publicKey.sec1
                $0.keyID = admin.publicKey.keyID.bytes
            }),
            try RosterRecord.sign(signer: admin, type: .node, message: TMNodeRecord.with {
                $0.scope = "scope-a"
                $0.nodeID = "hub-a"
                $0.kind = .node
                $0.identityPublicKey = hub.publicKey.sec1
                $0.keyID = hub.publicKey.keyID.bytes
                $0.mailbox = "hubmailboxaaaaaaaaaa"
                $0.natsUser = "U" + String(repeating: "H", count: 55)
                $0.peerNatsUser = peer
                $0.rolesAllowed = ["hub"]
            }),
        ]
        let roster = Roster.load(root: RootKey(scope: "scope-a", publicKey: root.publicKey), records: records, now: 0).roster
        XCTAssertNotNil(roster.node("hub-a"))
        var q = try deviceRequest(node: "node-x")
        q.natsUser = peer
        XCTAssertThrowsError(try ApproverRecords.checkRequest(q, roster: roster, reEnrol: false)) {
            XCTAssertEqual($0 as? ApprovalRefused, .claimTaken)
        }
    }

    func testGrantCarriesThePeerUser() throws {
        let scope = try TestScope()
        let q = try deviceRequest(node: "hub-b")
        let peer = "U" + String(repeating: "P", count: 55)
        let sr = try ApproverRecords.nodeRecord(admin: scope.admin, request: q, grant: Grant(rolesAllowed: ["hub"], peerNatsUser: peer))
        XCTAssertEqual(try TMNodeRecord(serializedBytes: sr.record).peerNatsUser, peer)
    }

    private func deviceRequest(node: String) throws -> TMJoinRequest {
        let id = P256.Signing.PrivateKey()
        let mailbox = try Mailbox.generate()
        return TMJoinRequest.with {
            $0.scope = "scope-a"
            $0.nodeID = node
            $0.kind = .node
            $0.identityPublicKey = id.publicKey.x963Representation
            $0.natsUser = "U" + String(repeating: "N", count: 55)
            $0.mailbox = mailbox
        }
    }
}
