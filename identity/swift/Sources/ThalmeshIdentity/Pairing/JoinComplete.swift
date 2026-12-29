import Foundation
import ThalmeshMessaging

extension Join {
    /// The signature context of a SignedJoinBundle.
    public static let bundleContext = "thalmesh.v1.JoinBundle"

    /// Checks a SignedJoinBundle (contracts 1.7 step 6): it must be signed by
    /// the admin key the challenge named, under the root the challenge named;
    /// the admin's AdminRecord inside must chain to that root; the bundle's
    /// records must load as a roster with a scope record; this device's node
    /// record must be valid, signed by that same admin, and carry exactly its
    /// scope, node id, kind, identity key, NATS user and mailbox; and every
    /// hub of the scope record must be a valid signed hub record; a hub_ca_pem,
    /// when present, must be PEM of CA certificates only. The plain hub_urls
    /// list is never used.
    public func complete(_ sb: TMSignedJoinBundle, now: Int64) throws -> Joined {
        guard let challenge, let b = try? TMJoinBundle(serializedBytes: sb.bundle),
              let rootPub = try? IdentityPublicKey(sec1: b.rootPublicKey),
              rootPub.keyID.bytes == challenge.rootKeyID,
              let adminID = KeyID(bytes: challenge.adminKeyID),
              Self.signedBy(sb, b, adminID)
        else {
            throw BundleRefused()
        }
        let root = RootKey(scope: request.scope, publicKey: rootPub)
        let records = [b.scopeRecord, b.nodeRecord] + b.adminRecords + b.hubRecords
        let roster = Roster.load(root: root, records: records, now: now).roster
        guard let scopeRecord = roster.scopeRecord,
              let node = roster.node(request.nodeID),
              roster.isAdmin(adminID), b.nodeRecord.signature.keyID == adminID.bytes,
              matches(node.record)
        else {
            throw BundleRefused()
        }
        // Every hub the ScopeRecord names must come with a valid signed
        // record; otherwise a relay could strip them and leave only unsigned
        // URLs.
        let hubs = roster.hubs()
        guard !hubs.isEmpty, hubs.count == scopeRecord.hubs.count else {
            throw BundleRefused()
        }
        // The hub CA becomes a trust anchor: only CA certificates pass (contracts 1.7 step 6).
        var hubCA: Data?
        if !b.hubCaPem.isEmpty {
            guard let certificates = try? HubCAPem.check(b.hubCaPem) else {
                throw BundleRefused()
            }
            hubCA = HubCAPem.pem(certificates)
        }
        return Joined(root: root, node: node, hubs: hubs, hubCAPem: hubCA)
    }

    /// Finds the AdminRecord for `adminID` in the bundle and checks the
    /// bundle signature under its key. Whether that admin is valid under the
    /// root is checked by the roster load that follows.
    private static func signedBy(_ sb: TMSignedJoinBundle, _ b: TMJoinBundle, _ adminID: KeyID) -> Bool {
        let sig = sb.signature
        guard sig.algorithm == .ecdsaP256Sha256, sig.keyID == adminID.bytes else {
            return false
        }
        return b.adminRecords.contains { sr in
            guard sr.type == .admin, let a = try? TMAdminRecord(serializedBytes: sr.record),
                  let pub = try? IdentityPublicKey(sec1: a.adminPublicKey), pub.keyID == adminID
            else {
                return false
            }
            return pub.verify(context: bundleContext, message: sb.bundle, signature: sig.value)
        }
    }

    private func matches(_ n: TMNodeRecord) -> Bool {
        n.scope == request.scope && n.nodeID == request.nodeID && n.kind == request.kind
            && n.identityPublicKey == request.identityPublicKey
            && n.natsUser == request.natsUser && n.mailbox == request.mailbox
    }
}
