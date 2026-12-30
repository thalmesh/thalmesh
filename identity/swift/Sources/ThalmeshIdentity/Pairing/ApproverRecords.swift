import Foundation
import SwiftProtobuf
import ThalmeshMessaging

/// The approver's builders (contracts 1.7 steps 5-6), for when the app is an
/// approver: the request check, the node record, the revocation of a
/// re-enrolled key, and the signed bundle. They mirror Go's pairing package.
public enum ApproverRecords {
    /// Checks a confirmed request against the approver's roster: the scope
    /// must be the roster's; the node id must not be enrolled unless
    /// `reEnrol` is set (and then with a new key); and the identity key,
    /// mailbox and NATS user must not be held by another node or named by a
    /// revocation, because two nodes sharing a claim are both rejected (N4)
    /// and a copied claim would evict the node holding it. For a
    /// re-enrolment it returns the enrolled node, whose key the approver
    /// revokes in the same operation. Mirrors Go's pairing.CheckRequest.
    public static func checkRequest(_ request: TMJoinRequest, roster: Roster, reEnrol: Bool) throws -> NodeView? {
        guard request.scope == roster.scope else {
            throw ApprovalRefused.otherScope
        }
        let key = try IdentityPublicKey(sec1: request.identityPublicKey).keyID
        let old = roster.node(request.nodeID)
        if old != nil && !reEnrol {
            throw ApprovalRefused.nodeExists
        }
        if let old, old.keyID == key {
            throw ApprovalRefused.sameKey
        }
        if claimTaken(request, key: key, roster: roster) {
            throw ApprovalRefused.claimTaken
        }
        return old
    }

    /// Whether another node holds the key, mailbox or NATS user of the
    /// request (as its NATS user or its peer user), an admin holds the NATS
    /// user, or a revocation names one of them.
    static func claimTaken(_ q: TMJoinRequest, key: KeyID, roster: Roster) -> Bool {
        if roster.isRevoked(key) {
            return true
        }
        for n in roster.allNodes() where n.record.nodeID != q.nodeID {
            if n.keyID == key || n.record.natsUser == q.natsUser || n.record.peerNatsUser == q.natsUser
                || inboxClash(n.record, q) {
                return true
            }
        }
        // Mailboxes, admin key ids in hex and peer hubs' node ids are one
        // inbox namespace (N4); the joiner may become a hub, so its node id
        // counts too.
        if roster.inboxOfAdmin(q.mailbox) || roster.inboxOfAdmin(q.nodeID) {
            return true
        }
        // NATS users, peer users and admin users share one namespace (N4).
        if roster.adminNATSUsers().contains(q.natsUser) {
            return true
        }
        return roster.revocations().contains { $0.mailbox == q.mailbox || $0.natsUser == q.natsUser }
    }

    /// The request's mailbox or node id names an inbox node `n` holds (its
    /// mailbox, or its node id when it is a hub with a peer user).
    private static func inboxClash(_ n: TMNodeRecord, _ q: TMJoinRequest) -> Bool {
        let held = n.peerNatsUser.isEmpty ? [n.mailbox] : [n.mailbox, n.nodeID]
        return held.contains(q.mailbox) || held.contains(q.nodeID)
    }

    /// Signs the node record for a confirmed request.
    public static func nodeRecord(admin: any IdentitySigner, request q: TMJoinRequest, grant: Grant) throws -> TMSignedRecord {
        let pub = try IdentityPublicKey(sec1: q.identityPublicKey)
        let record = TMNodeRecord.with {
            $0.scope = q.scope
            $0.nodeID = q.nodeID
            $0.kind = q.kind
            $0.identityPublicKey = q.identityPublicKey
            $0.keyID = pub.keyID.bytes
            $0.mailbox = q.mailbox
            $0.natsUser = q.natsUser
            $0.rolesAllowed = grant.rolesAllowed
            $0.hubLeafUrls = grant.hubLeafURLs
            $0.appWebsocketUrls = grant.appWebSocketURLs
            $0.peerNatsUser = grant.peerNatsUser
            $0.enrolledAtUnixMs = grant.enrolledAtUnixMs
        }
        return try RosterRecord.sign(signer: admin, type: .node, message: record)
    }

    /// Revokes the identity key of a node being re-enrolled, and names its
    /// NATS user and mailbox, for the check of new devices.
    public static func reEnrolRevocation(admin: any IdentitySigner, old: NodeView, atUnixMs: Int64) throws -> TMSignedRecord {
        let record = TMRevocationRecord.with {
            $0.scope = old.record.scope
            $0.keyID = old.keyID.bytes
            $0.nodeID = old.record.nodeID
            $0.reason = .retired
            $0.revokedAtUnixMs = atUnixMs
            $0.natsUser = old.record.natsUser
            $0.mailbox = old.record.mailbox
        }
        return try RosterRecord.sign(signer: admin, type: .revocation, message: record)
    }

    /// Assembles the JoinBundle and signs it with the approving admin, the
    /// key the challenge named. `records` holds the scope record, the admin
    /// records and the hub node records; they are sorted into their fields
    /// by type. `hubCAPem`, when given and not empty, must pass
    /// `HubCAPem.check`: the device refuses a bundle with anything else.
    /// Empty counts as none, as on the device.
    public static func bundle(
        admin: any IdentitySigner,
        root: IdentityPublicKey,
        node: TMSignedRecord,
        records: [TMSignedRecord],
        caHint: String,
        hubCAPem: Data? = nil
    ) throws -> TMSignedJoinBundle {
        var b = joinBundle(root: root, node: node, records: records, caHint: caHint)
        if let hubCAPem, !hubCAPem.isEmpty {
            try HubCAPem.check(hubCAPem)
            b.hubCaPem = hubCAPem
        }
        let raw = try b.serializedData()
        let value = try admin.signNormalized(context: Join.bundleContext, message: raw)
        return TMSignedJoinBundle.with {
            $0.bundle = raw
            $0.signature = TMSignature.with {
                $0.algorithm = .ecdsaP256Sha256
                $0.keyID = admin.publicKey.keyID.bytes
                $0.value = value
            }
        }
    }

    /// The unsigned JoinBundle of `bundle`.
    static func joinBundle(root: IdentityPublicKey, node: TMSignedRecord, records: [TMSignedRecord], caHint: String) -> TMJoinBundle {
        var b = TMJoinBundle()
        b.nodeRecord = node
        b.rootPublicKey = root.sec1
        b.caCertPathHint = caHint
        for r in records {
            switch r.type {
            case .scope: b.scopeRecord = r
            case .admin: b.adminRecords.append(r)
            case .node: b.hubRecords.append(r)
            default: continue
            }
        }
        return b
    }
}
