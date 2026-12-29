import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

/// A2 for admin records (nats_user, duplicates) and N4 against admin NATS users.
final class AdminRecordTests: XCTestCase {
    private let scope = "scope-a"
    private let now: Int64 = 1_800_000_000_000
    private let root = SoftwareSigner()
    private let admin = SoftwareSigner()
    private let user = "U" + String(repeating: "M", count: 55)

    private func adminRecord(
        _ key: SoftwareSigner, user: String, label: String, issuedAt: Int64 = 0
    ) throws -> TMSignedRecord {
        var a = TMAdminRecord()
        a.issuedAtUnixMs = issuedAt
        a.scope = scope
        a.adminPublicKey = key.publicKey.sec1
        a.keyID = key.publicKey.keyID.bytes
        a.natsUser = user
        a.label = label
        return try RosterRecord.sign(signer: root, type: .admin, message: a)
    }

    private func load(_ records: [TMSignedRecord]) -> (roster: Roster, rules: [Int: String]) {
        let (roster, rejected) = Roster.load(
            root: RootKey(scope: scope, publicKey: root.publicKey), records: records, now: now)
        return (roster, Dictionary(uniqueKeysWithValues: rejected.map { ($0.index, $0.rule) }))
    }

    func testBadNATSUserIsA2() throws {
        let (roster, rules) = load([try adminRecord(admin, user: "not-an-nkey", label: "x")])
        XCTAssertEqual(rules, [0: "A2"])
        XCTAssertFalse(roster.isAdmin(admin.publicKey.keyID))
        XCTAssertFalse(roster.isKnownAdmin(admin.publicKey.keyID))
    }

    func testDuplicateRecordsKeepTheOneWithMoreFields() throws {
        let kept = try adminRecord(admin, user: user, label: "x")
        let fewer = try adminRecord(admin, user: "", label: "x")
        for records in [[kept, fewer], [fewer, kept]] {
            let (roster, rules) = load(records)
            XCTAssertEqual(rules, [records.firstIndex(of: fewer)!: "A2"])
            XCTAssertTrue(roster.isAdmin(admin.publicKey.keyID))
            XCTAssertEqual(roster.adminNATSUsers(), [user])
        }
    }

    func testNewestRecordWinsOverMoreFields() throws {
        let older = try adminRecord(admin, user: user, label: "x", issuedAt: 1)
        let newer = try adminRecord(admin, user: "", label: "", issuedAt: 2)
        for records in [[older, newer], [newer, older]] {
            let (roster, rules) = load(records)
            XCTAssertEqual(rules, [records.firstIndex(of: older)!: "A2"])
            XCTAssertTrue(roster.isAdmin(admin.publicKey.keyID))
            XCTAssertTrue(roster.adminNATSUsers().isEmpty)
        }
    }

    func testRootRevokedAdminDoesNotShareItsNATSUser() throws {
        let other = SoftwareSigner()
        var rv = TMRevocationRecord()
        rv.scope = scope
        rv.keyID = admin.publicKey.keyID.bytes
        let revoked = try RosterRecord.sign(signer: root, type: .revocation, message: rv)
        let (roster, rules) = load([
            try adminRecord(admin, user: user, label: "x"), try adminRecord(other, user: user, label: "y"), revoked,
        ])
        XCTAssertEqual(rules, [0: "A3"])
        XCTAssertFalse(roster.isAdmin(admin.publicKey.keyID))
        XCTAssertTrue(roster.isAdmin(other.publicKey.keyID))
    }

    func testTwoAdminsSharingANATSUserAreBothRefused() throws {
        let other = SoftwareSigner()
        let (roster, rules) = load([
            try adminRecord(admin, user: user, label: "x"), try adminRecord(other, user: user, label: "y"),
        ])
        XCTAssertEqual(rules, [0: "A2", 1: "A2"])
        XCTAssertFalse(roster.isAdmin(admin.publicKey.keyID))
        XCTAssertFalse(roster.isAdmin(other.publicKey.keyID))
    }

    func testNodeClaimingAnAdminNATSUserIsN4() throws {
        let sender = SoftwareSigner()
        let peer = SoftwareSigner()
        func node(_ id: String, key: SoftwareSigner, natsUser: String, peerUser: String = "") -> TMNodeRecord {
            var n = TMNodeRecord()
            n.scope = scope
            n.nodeID = id
            n.kind = .node
            n.identityPublicKey = key.publicKey.sec1
            n.keyID = key.publicKey.keyID.bytes
            n.mailbox = "mailbox" + String(repeating: id == "node-a" ? "a" : "b", count: 8)
            n.natsUser = natsUser
            if !peerUser.isEmpty {
                n.peerNatsUser = peerUser
                n.rolesAllowed = ["hub"]
            }
            n.enrolledAtUnixMs = now - 1000
            return n
        }
        let other = "U" + String(repeating: "B", count: 55)
        let (roster, rules) = load([
            try adminRecord(admin, user: user, label: "x"),
            try RosterRecord.sign(signer: admin, type: .node, message: node("node-a", key: sender, natsUser: user)),
            try RosterRecord.sign(
                signer: admin, type: .node, message: node("node-b", key: peer, natsUser: other, peerUser: user)),
        ])
        XCTAssertEqual(rules, [1: "N4", 2: "N4"])
        XCTAssertTrue(roster.isAdmin(admin.publicKey.keyID))
        XCTAssertTrue(roster.allNodes().isEmpty)
    }
}
