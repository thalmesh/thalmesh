import Foundation
import ThalmeshMessaging

extension RosterLoader {
    /// Rules S1-S4; keeps the highest valid version.
    mutating func scopePass() {
        var valid: [Parsed<TMScopeRecord>] = []
        for p in scopes {
            if !RosterRecord.verified(p.sr, by: root.publicKey) {
                reject(p, "S1", "not signed by the scope root")
            } else if p.msg.rootPublicKey != root.publicKey.sec1 {
                reject(p, "S2", "root_public_key is not the pinned root")
            } else if !p.msg.hubs.allSatisfy(RosterFields.isNodeID) {
                reject(p, "S3", "hubs holds a bad node id")
            } else {
                valid.append(p)
            }
        }
        while !valid.isEmpty {
            let (best, rest) = Self.highestScope(valid)
            if best.count == 1 {
                roster.scopeRecord = best[0].msg
                for p in rest {
                    reject(p, "S4", "superseded by version \(best[0].msg.version)")
                }
                return
            }
            for p in best {
                reject(p, "S4", "two different scope records with version \(p.msg.version)")
            }
            valid = rest
        }
    }

    /// Splits `valid` into the distinct records of the highest version and
    /// the rest. Byte-identical copies count once.
    private static func highestScope(
        _ valid: [Parsed<TMScopeRecord>]
    ) -> (best: [Parsed<TMScopeRecord>], rest: [Parsed<TMScopeRecord>]) {
        let top = valid.map(\.msg.version).max() ?? 0
        var best: [Parsed<TMScopeRecord>] = []
        var rest: [Parsed<TMScopeRecord>] = []
        for p in valid {
            if p.msg.version != top {
                rest.append(p)
            } else if !best.contains(where: { $0.sr.record == p.sr.record }) {
                best.append(p)
            }
        }
        return (best, rest)
    }

    /// Rules A1 and A2. Returns every root-signed admin key, the candidates;
    /// A3 (not revoked) is applied after the revocation pass. A2 also refuses
    /// a nats_user that is not a user nkey. Of several records for one key the
    /// same one is kept everywhere (`betterAdmin`); the others are listed under
    /// A2. Two admin keys with the same nats_user are both refused (A2).
    mutating func adminPass() -> [KeyID: Roster.AdminKey] {
        var best: [KeyID: (parsed: Parsed<TMAdminRecord>, key: IdentityPublicKey)] = [:]
        for p in adminRecords {
            let key = RosterFields.signingKey(p.msg.adminPublicKey, keyID: p.msg.keyID)
            if !RosterRecord.verified(p.sr, by: root.publicKey) {
                reject(p, "A1", "not signed by the scope root")
            } else if let key, key.keyID == root.publicKey.keyID {
                reject(p, "A2", "the scope root cannot also be an admin")
            } else if !p.msg.natsUser.isEmpty && !RosterFields.isNATSUser(p.msg.natsUser) {
                reject(p, "A2", "nats_user is not a user nkey")
            } else if let key {
                if let cur = best[key.keyID], !Self.betterAdmin(p, cur.parsed) {
                    reject(p, "A2", "another record for the same admin key is kept")
                    continue
                } else if let cur = best[key.keyID] {
                    reject(cur.parsed, "A2", "another record for the same admin key is kept")
                }
                best[key.keyID] = (p, key)
            } else {
                reject(p, "A2", "admin key or key_id invalid")
            }
        }
        return uniqueAdminUsers(best)
    }

    /// The later issued_at (so the root changes an admin's record by issuing
    /// a newer one), then more of label and nats_user set, then the smaller
    /// record bytes.
    static func betterAdmin(_ a: Parsed<TMAdminRecord>, _ b: Parsed<TMAdminRecord>) -> Bool {
        func fields(_ p: Parsed<TMAdminRecord>) -> Int {
            [p.msg.label, p.msg.natsUser].filter { !$0.isEmpty }.count
        }
        if a.msg.issuedAtUnixMs != b.msg.issuedAtUnixMs {
            return a.msg.issuedAtUnixMs > b.msg.issuedAtUnixMs
        }
        if fields(a) != fields(b) {
            return fields(a) > fields(b)
        }
        return a.sr.record.lexicographicallyPrecedes(b.sr.record)
    }

    /// Refuses (A2) every admin whose nats_user another admin also claims,
    /// and returns the rest. Admins the root has revoked do not count: a new
    /// admin may reuse the nats_user of a root-revoked one.
    private mutating func uniqueAdminUsers(
        _ best: [KeyID: (parsed: Parsed<TMAdminRecord>, key: IdentityPublicKey)]
    ) -> [KeyID: Roster.AdminKey] {
        let rootRevoked = rootRevokedKeys(best)
        var count: [String: Int] = [:]
        for (id, entry) in best where !entry.parsed.msg.natsUser.isEmpty && !rootRevoked.contains(id) {
            count[entry.parsed.msg.natsUser, default: 0] += 1
        }
        var out: [KeyID: Roster.AdminKey] = [:]
        for (id, entry) in best {
            let user = entry.parsed.msg.natsUser
            if !user.isEmpty, count[user, default: 0] > 1, !rootRevoked.contains(id) {
                reject(entry.parsed, "A2", "nats_user shared with another admin")
            } else {
                out[id] = Roster.AdminKey(record: entry.parsed.msg, recordIndex: entry.parsed.index, publicKey: entry.key)
            }
        }
        return out
    }

    /// Key ids of counting root revocations (contracts 1.4): signed by the
    /// root and passing V2-V4 (a 16-byte key id that is not the root's,
    /// fields matching their patterns and the revoked node's record). V4
    /// compares against node records signed by the admins in `best`.
    private mutating func rootRevokedKeys(
        _ best: [KeyID: (parsed: Parsed<TMAdminRecord>, key: IdentityPublicKey)]
    ) -> Set<KeyID> {
        var admins: [KeyID: Roster.AdminKey] = [:]
        for (id, entry) in best {
            admins[id] = Roster.AdminKey(record: entry.parsed.msg, recordIndex: entry.parsed.index, publicKey: entry.key)
        }
        fieldAdmins = admins
        var out = Set<KeyID>()
        for r in revocations where RosterRecord.verified(r.sr, by: root.publicKey) {
            guard let id = KeyID(bytes: r.msg.keyID), id != root.publicKey.keyID,
                  revocationFieldsOK(r.msg, id, admins)
            else {
                continue
            }
            out.insert(id)
        }
        return out
    }
}
