import Foundation
import SwiftProtobuf
import ThalmeshMessaging

/// Load's state through its passes (SPEC 2.1).
struct RosterLoader {
    /// The clock skew allowed on created_at (2 minutes).
    static let skewMs: Int64 = 2 * 60 * 1000

    let root: RootKey
    let nowMs: Int64
    var roster: Roster
    var rejected: [RejectedRecord] = []
    var scopes: [Parsed<TMScopeRecord>] = []
    var adminRecords: [Parsed<TMAdminRecord>] = []
    var revocations: [Parsed<TMRevocationRecord>] = []
    var nodeRecords: [Parsed<TMNodeRecord>] = []
    var epochRecords: [Parsed<TMEpochKeyRecord>] = []
    var claimRecords: [Parsed<TMSchedulerClaim>] = []
    /// The admins V4 matches node records against (set with the A2
    /// exemption, used by the revocation pass too).
    var fieldAdmins: [KeyID: Roster.AdminKey] = [:]

    init(root: RootKey, nowMs: Int64) {
        self.root = root
        self.nowMs = nowMs
        self.roster = Roster(root: root)
    }

    mutating func reject(_ index: Int, _ type: TMRecordType, _ rule: String, _ reason: String) {
        rejected.append(RejectedRecord(index: index, type: type, rule: rule, reason: reason))
    }

    mutating func reject<M>(_ p: Parsed<M>, _ rule: String, _ reason: String) {
        reject(p.index, p.sr.type, rule, reason)
    }

    /// Rule R1: a known type, a known signature algorithm with a 16-byte key
    /// id, a record that parses, and the anchor's scope.
    mutating func decode(_ index: Int, _ sr: TMSignedRecord) {
        switch sr.type {
        case .scope:
            scopes += parse(index, sr, TMScopeRecord.self, scopeOf: \.scope)
        case .admin:
            adminRecords += parse(index, sr, TMAdminRecord.self, scopeOf: \.scope)
        case .node:
            nodeRecords += parse(index, sr, TMNodeRecord.self, scopeOf: \.scope)
        case .epochKey:
            epochRecords += parse(index, sr, TMEpochKeyRecord.self, scopeOf: \.scope)
        case .revocation:
            revocations += parse(index, sr, TMRevocationRecord.self, scopeOf: \.scope)
        case .schedulerClaim:
            claimRecords += parse(index, sr, TMSchedulerClaim.self, scopeOf: \.scope)
        case .lease:
            _ = parse(index, sr, TMLeaseRecord.self, scopeOf: \.scope)
        default:
            reject(index, sr.type, "R1", "unknown record type \(sr.type.rawValue)")
        }
    }

    private mutating func parse<M: Message>(
        _ index: Int,
        _ sr: TMSignedRecord,
        _ type: M.Type,
        scopeOf: KeyPath<M, String>
    ) -> [Parsed<M>] {
        guard let signer = RosterRecord.signerID(sr) else {
            reject(index, sr.type, "R1", "unknown signature algorithm or bad key id")
            return []
        }
        guard let msg = try? M(serializedBytes: sr.record) else {
            reject(index, sr.type, "R1", "record does not parse")
            return []
        }
        guard msg[keyPath: scopeOf] == root.scope else {
            reject(index, sr.type, "R1", "scope \(msg[keyPath: scopeOf]) is not \(root.scope)")
            return []
        }
        return [Parsed(index: index, sr: sr, signer: signer, msg: msg)]
    }
}

extension Roster {
    /// Verifies `records` against `root` and builds the scope's roster at
    /// `now` (unix ms). Records that fail a rule are left out and listed; the
    /// rest stand on their own, so one bad record never hides a good one. The
    /// passes run in the order of SPEC 2.1: scope, admins, revocations,
    /// nodes, epoch keys, scheduler claims.
    public static func load(
        root: RootKey,
        records: [TMSignedRecord],
        now: Int64
    ) -> (roster: Roster, rejected: [RejectedRecord]) {
        var loader = RosterLoader(root: root, nowMs: now)
        for (index, sr) in records.enumerated() {
            loader.decode(index, sr)
        }
        loader.scopePass()
        let candidates = loader.adminPass()
        loader.roster.known = candidates
        loader.revocationPass(candidates)
        for (id, admin) in candidates where loader.roster.revoked[id] == nil {
            loader.roster.admins[id] = admin
        }
        loader.nodePass()
        loader.epochPass()
        loader.claimPass()
        return (loader.roster, loader.rejected.sorted { $0.index < $1.index })
    }
}
