import CryptoKit
import Foundation
import ThalmeshMessaging

extension RosterLoader {
    /// Rules N1-N3 per record, then N4 across records.
    mutating func nodePass() {
        var ok: [Parsed<TMNodeRecord>] = []
        for p in nodeRecords {
            let keyID = KeyID(bytes: p.msg.keyID)
            if let admin = roster.admins[p.signer], RosterRecord.verified(p.sr, by: admin.publicKey) {
                if !RosterFields.nodeFieldsOK(p.msg) {
                    reject(p, "N2", "bad fields")
                } else if let keyID, roster.revoked[keyID] != nil {
                    reject(p, "N3", "identity key revoked")
                } else {
                    ok.append(p)
                }
            } else {
                reject(p, "N1", "not signed by a valid admin")
            }
        }
        for p in resolveNodes(ok) {
            if let key = try? IdentityPublicKey(sec1: p.msg.identityPublicKey) {
                roster.addNode(p.msg, publicKey: key)
            }
        }
    }

    /// Rule N4. For one node id the latest enrolled_at wins (a re-enrolment);
    /// a tie between different records rejects them all. A key id, mailbox or
    /// NATS user claimed by two node ids rejects both claims.
    private mutating func resolveNodes(_ ok: [Parsed<TMNodeRecord>]) -> [Parsed<TMNodeRecord>] {
        var latest: [String: [Parsed<TMNodeRecord>]] = [:]
        for p in ok {
            let id = p.msg.nodeID
            let cur = latest[id] ?? []
            if cur.isEmpty || p.msg.enrolledAtUnixMs > cur[0].msg.enrolledAtUnixMs {
                for old in cur {
                    reject(old, "N4", "superseded by a later enrolment of \(id)")
                }
                latest[id] = [p]
            } else if p.msg.enrolledAtUnixMs == cur[0].msg.enrolledAtUnixMs {
                if cur[0].sr.record != p.sr.record {
                    latest[id] = cur + [p]
                }
            } else {
                reject(p, "N4", "superseded by a later enrolment of \(id)")
            }
        }
        var single: [Parsed<TMNodeRecord>] = []
        for ps in latest.values {
            if ps.count > 1 {
                for p in ps {
                    reject(p, "N4", "two different records enrol \(p.msg.nodeID) at the same time")
                }
            } else {
                single.append(ps[0])
            }
        }
        return dropSharedClaims(single)
    }

    /// Rejects nodes that share a key id, inbox or NATS user with another
    /// node id or an admin (N4).
    private mutating func dropSharedClaims(_ nodes: [Parsed<TMNodeRecord>]) -> [Parsed<TMNodeRecord>] {
        var count: [String: Int] = [:]
        for p in nodes {
            for c in Self.claims(p.msg) {
                count[c, default: 0] += 1
            }
        }
        // A valid admin's NATS user is taken too: a node claiming it is
        // rejected, the admin stays.
        for admin in roster.admins.values where !admin.record.natsUser.isEmpty {
            count["u:" + admin.record.natsUser, default: 0] += 1
        }
        // Every root-signed admin key id in hex (revoked or not) names an
        // inbox: a node's mailbox or a peer hub's node id equal to it is taken.
        for id in roster.known.keys {
            count["i:" + id.description, default: 0] += 1
        }
        var out: [Parsed<TMNodeRecord>] = []
        for p in nodes {
            if Self.claims(p.msg).contains(where: { count[$0, default: 0] > 1 }) {
                reject(p, "N4", "key, inbox or NATS user shared with another node or an admin")
            } else {
                out.append(p)
            }
        }
        return out
    }

    /// What a node claims (N4), each once: its key, its inboxes (its mailbox,
    /// and for a hub with a peer user its node id: both name _INBOX_ prefixes,
    /// like an admin key id in hex) and its NATS users (one namespace).
    static func claims(_ n: TMNodeRecord) -> [String] {
        var c = ["k:" + n.keyID.hexString]
        if !n.mailbox.isEmpty {
            c.append("i:" + n.mailbox)
        }
        if !n.peerNatsUser.isEmpty && n.nodeID != n.mailbox {
            c.append("i:" + n.nodeID)
        }
        if !n.natsUser.isEmpty {
            c.append("u:" + n.natsUser)
        }
        if !n.peerNatsUser.isEmpty && n.peerNatsUser != n.natsUser {
            c.append("u:" + n.peerNatsUser)
        }
        return c
    }

    /// Rules E1-E3; keeps each node's newest key.
    mutating func epochPass() {
        for p in epochRecords {
            let e = p.msg
            if let node = roster.nodes[e.nodeID], node.keyID == p.signer, RosterRecord.verified(p.sr, by: node.publicKey) {
                if !Self.epochKeyOK(e) {
                    reject(p, "E2", "public key or epoch_key_id invalid")
                } else if e.createdAtUnixMs <= 0 || e.createdAtUnixMs - Self.skewMs > nowMs {
                    reject(p, "E3", "created_at is not positive or is in the future")
                } else {
                    roster.offerEpochKey(e)
                }
            } else {
                reject(p, "E1", "not signed by the identity key of a valid node \(e.nodeID)")
            }
        }
    }

    /// Rule E2: a valid P-256 point whose epoch key id matches.
    private static func epochKeyOK(_ e: TMEpochKeyRecord) -> Bool {
        guard (try? P256.KeyAgreement.PublicKey(x963Representation: e.publicKey)) != nil else {
            return false
        }
        return KeyID.epoch(publicKey: e.publicKey).bytes == e.epochKeyID
    }
}
