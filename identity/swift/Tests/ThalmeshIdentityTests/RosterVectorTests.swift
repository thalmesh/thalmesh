import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

private struct RosterFile: Decodable {
    struct Rejected: Decodable {
        let index: Int
        let rule: String
    }
    struct Node: Decodable {
        let nodeId: String
        let keyId: String
    }
    struct RevocationShown: Decodable {
        let keyId: String
        let nodeId: String
        let natsUser: String
        let mailbox: String
    }
    struct Lease: Decodable {
        let record: String
        let valid: Bool
    }
    struct Claim: Decodable {
        let hostNode: String
        let schedulerRole: String
        let epoch: UInt64
        let conflict: Bool
    }
    struct Expect: Decodable {
        let rejected: [Rejected]
        let scopeVersion: UInt64
        let admins: [String]
        let nodes: [Node]
        let hubs: [String]
        let revoked: [String]
        let revocationRecords: [RevocationShown]
        let currentEpochKeys: [String: String]
        let claims: [Claim]
        let leases: [Lease]?
    }
    struct Case: Decodable {
        let name: String
        let records: [String]
        let expect: Expect
    }
    let scope: String
    let rootPublicKey: String
    let nowUnixMs: Int64
    let cases: [Case]
}

final class RosterVectorTests: XCTestCase {
    func testLoadCases() throws {
        let file = try VectorFiles.load("roster/roster.json", as: RosterFile.self)
        let root = RootKey(scope: file.scope, publicKey: try IdentityPublicKey(sec1: hex(file.rootPublicKey)))
        XCTAssertFalse(file.cases.isEmpty)
        for c in file.cases {
            let records = try c.records.map(signedRecord)
            let (roster, rejected) = Roster.load(root: root, records: records, now: file.nowUnixMs)
            let e = c.expect
            XCTAssertEqual(rejected.map { "\($0.index) \($0.rule)" }, e.rejected.map { "\($0.index) \($0.rule)" }, c.name)
            XCTAssertEqual(roster.scopeRecord?.version, e.scopeVersion, c.name)
            XCTAssertEqual(adminIDs(roster, records: records), e.admins, c.name)
            XCTAssertEqual(
                roster.allNodes().map { "\($0.record.nodeID) \($0.keyID)" },
                e.nodes.map { "\($0.nodeId) \($0.keyId)" }, c.name)
            XCTAssertEqual(roster.hubs().map(\.record.nodeID), e.hubs, c.name)
            XCTAssertEqual(roster.revocations().map(\.keyID.hexString), e.revoked, c.name)
            XCTAssertEqual(
                roster.revocations().map { "\($0.keyID.hexString) \($0.nodeID) \($0.natsUser) \($0.mailbox)" },
                e.revocationRecords.map { "\($0.keyId) \($0.nodeId) \($0.natsUser) \($0.mailbox)" }, c.name)
            var epochs: [String: String] = [:]
            for n in roster.allNodes() {
                epochs[n.record.nodeID] = roster.currentEpochKey(n.record.nodeID)?.epochKeyID.description
            }
            XCTAssertEqual(epochs.compactMapValues { $0 }, e.currentEpochKeys, c.name)
            XCTAssertEqual(
                roster.allClaims(),
                e.claims.map {
                    HostClaim(hostNode: $0.hostNode, schedulerRole: $0.schedulerRole, epoch: $0.epoch, conflict: $0.conflict)
                }, c.name)
            XCTAssertTrue(roster.allClaims().allSatisfy { roster.claim($0.hostNode) == $0 }, c.name)
            for l in e.leases ?? [] {
                let valid = (try? roster.verifyLease(signedRecord(l.record))) != nil
                XCTAssertEqual(valid, l.valid, "\(c.name): lease")
            }
        }
    }

    /// The admins among every key the roster could name: the ids of the
    /// valid admin records in the case, sorted.
    private func adminIDs(_ roster: Roster, records: [TMSignedRecord]) -> [String] {
        var ids: [String] = []
        for sr in records where sr.type == .admin {
            if let a = try? TMAdminRecord(serializedBytes: sr.record), let id = KeyID(bytes: a.keyID),
               roster.isAdmin(id) {
                ids.append(id.description)
            }
        }
        return Array(Set(ids)).sorted()
    }
}
