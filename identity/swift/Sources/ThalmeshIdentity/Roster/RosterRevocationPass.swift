import Foundation
import ThalmeshMessaging

/// A revocation record that passed V1-V4 on its own, with who signed it.
struct CheckedRevocation {
    let parsed: Parsed<TMRevocationRecord>
    let target: KeyID
    /// The signing admin; nil when the root signed.
    let admin: KeyID?

    /// Picks deterministically among valid revocations of one key, so every
    /// reader shows the same one: a root-signed one first, then the one with
    /// more of node_id, nats_user and mailbox set, then the smaller record
    /// bytes.
    func better(than other: CheckedRevocation) -> Bool {
        if (admin == nil) != (other.admin == nil) {
            return admin == nil
        }
        if setFields != other.setFields {
            return setFields > other.setFields
        }
        return parsed.sr.record.lexicographicallyPrecedes(other.parsed.sr.record)
    }

    private var setFields: Int {
        [parsed.msg.nodeID, parsed.msg.natsUser, parsed.msg.mailbox].filter { !$0.isEmpty }.count
    }
}

extension RosterLoader {
    /// Rules V1-V4 (SPEC 2.1), then A3:
    /// - root revocations always count; the root itself cannot be revoked;
    /// - a revocation of an admin key by an admin the root has not revoked
    ///   counts and is never undone, so two admins revoking each other are
    ///   both out;
    /// - any other admin-signed revocation counts only if its signer is a
    ///   valid admin after the two steps above (a since-revoked admin's
    ///   revocations are ignored, like everything else it signed).
    mutating func revocationPass(_ candidates: [KeyID: Roster.AdminKey]) {
        let checked = revocations.compactMap { checkRevocation($0, candidates) }
        let rootRevoked = Set(checked.filter { $0.admin == nil }.map(\.target))
        var revokedAdmin = Set<KeyID>()
        for r in checked where candidates[r.target] != nil {
            if r.admin.map({ !rootRevoked.contains($0) }) ?? true {
                revokedAdmin.insert(r.target)
            }
        }
        var shown: [KeyID: CheckedRevocation] = [:]
        for r in checked {
            let counts: Bool
            if let admin = r.admin {
                counts = candidates[r.target] != nil && !rootRevoked.contains(admin) || !revokedAdmin.contains(admin)
            } else {
                counts = true
            }
            guard counts else {
                reject(r.parsed, "V1", "signed by an admin that is revoked")
                continue
            }
            roster.addNamed(r.parsed.msg)
            if let cur = shown[r.target], !r.better(than: cur) {
                continue
            }
            shown[r.target] = r
            roster.revoked[r.target] = r.parsed.msg
        }
        for (id, admin) in candidates where roster.revoked[id] != nil {
            for p in adminRecords where p.index == admin.recordIndex {
                reject(p, "A3", "admin key revoked")
            }
        }
    }

    /// V1-V4 on one record: signed by the root or by a root-signed admin
    /// (V1), and what it says is well formed (V2-V4).
    private mutating func checkRevocation(
        _ p: Parsed<TMRevocationRecord>,
        _ candidates: [KeyID: Roster.AdminKey]
    ) -> CheckedRevocation? {
        var admin: KeyID?
        if !RosterRecord.verified(p.sr, by: root.publicKey) {
            guard let signer = candidates[p.signer], RosterRecord.verified(p.sr, by: signer.publicKey) else {
                reject(p, "V1", "not signed by the root or an admin")
                return nil
            }
            admin = p.signer
        }
        switch revokedKey(p.msg) {
        case let .success(id):
            return CheckedRevocation(parsed: p, target: id, admin: admin)
        case let .failure(broken):
            reject(p, broken.rule, broken.reason)
            return nil
        }
    }

    /// V2-V4: a 16-byte key id (V2) that is not the root's (V3), and a node
    /// id, a NATS user and a mailbox that are empty or match their token
    /// patterns (V4).
    /// The revoked key, or the rule the record breaks. It reads the record
    /// alone: no other record decides whether a revocation is well formed.
    func revokedKey(_ rv: TMRevocationRecord) -> Result<KeyID, BrokenRevocation> {
        guard let id = KeyID(bytes: rv.keyID) else {
            return .failure(BrokenRevocation(rule: "V2", reason: "key_id is not 16 bytes"))
        }
        guard id != root.publicKey.keyID else {
            return .failure(BrokenRevocation(rule: "V3", reason: "the scope root cannot be revoked"))
        }
        guard rv.nodeID.isEmpty || RosterFields.isNodeID(rv.nodeID) else {
            return .failure(BrokenRevocation(rule: "V4", reason: "node_id is malformed"))
        }
        guard rv.natsUser.isEmpty || RosterFields.isNATSUser(rv.natsUser) else {
            return .failure(BrokenRevocation(rule: "V4", reason: "nats_user is malformed"))
        }
        guard rv.mailbox.isEmpty || RosterFields.isMailbox(rv.mailbox) else {
            return .failure(BrokenRevocation(rule: "V4", reason: "mailbox is malformed"))
        }
        return .success(id)
    }
}
