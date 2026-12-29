import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshIdentity

/// sas.json approver_checks: the approver's request check gives the same
/// verdict as Go for every case.
final class ApproverCheckVectorTests: XCTestCase {
    private struct SASFile: Decodable {
        struct Case: Decodable {
            let name: String
            let request: String
            let reEnrol: Bool
            let verdict: String
        }
        struct Checks: Decodable {
            let rosterRecords: [String]
            let cases: [Case]
        }
        let approverChecks: Checks
    }

    private struct RosterHead: Decodable {
        let scope: String
        let rootPublicKey: String
        let nowUnixMs: Int64
    }

    func testApproverChecks() throws {
        let file = try VectorFiles.load("sas/sas.json", as: SASFile.self)
        let head = try VectorFiles.load("roster/roster.json", as: RosterHead.self)
        let records = try file.approverChecks.rosterRecords.map { try TMSignedRecord(serializedBytes: hex($0)) }
        let root = RootKey(scope: head.scope, publicKey: try IdentityPublicKey(sec1: hex(head.rootPublicKey)))
        let roster = Roster.load(root: root, records: records, now: head.nowUnixMs).roster
        XCTAssertFalse(file.approverChecks.cases.isEmpty)
        for c in file.approverChecks.cases {
            let q = try TMJoinRequest(serializedBytes: hex(c.request))
            XCTAssertEqual(verdict { try ApproverRecords.checkRequest(q, roster: roster, reEnrol: c.reEnrol) }, c.verdict, c.name)
        }
    }

    private func verdict(_ check: () throws -> NodeView?) -> String {
        do {
            _ = try check()
            return "ok"
        } catch let e as ApprovalRefused {
            switch e {
            case .otherScope: return "other_scope"
            case .nodeExists: return "node_exists"
            case .claimTaken: return "claim_taken"
            case .sameKey: return "same_key"
            }
        } catch {
            return "error: \(error)"
        }
    }
}
