import Foundation
import ThalmeshMessaging

/// The verified view of one scope's records. It is read-only; a change in
/// the ROSTER bucket means a new `load`.
public struct Roster: Sendable {
    /// The pinned root this roster was verified against.
    public let root: RootKey
    /// The valid scope record of the highest version, if any.
    public internal(set) var scopeRecord: TMScopeRecord?

    struct AdminKey {
        let record: TMAdminRecord
        let recordIndex: Int
        let publicKey: IdentityPublicKey
    }

    var admins: [KeyID: AdminKey] = [:]
    var known: [KeyID: AdminKey] = [:]
    var revoked: [KeyID: TMRevocationRecord] = [:]
    /// The NATS users and mailboxes that valid revocations name.
    var namedUsers: Set<String> = []
    var namedMailboxes: Set<String> = []
    var nodes: [String: NodeView] = [:]
    var byKey: [KeyID: String] = [:]
    var epochs: [String: PublishedEpochKey] = [:]
    var claims: [String: HostClaim] = [:]

    init(root: RootKey) {
        self.root = root
    }

    /// The scope id.
    public var scope: String {
        root.scope
    }

    /// The valid, unrevoked node with `id`.
    public func node(_ id: String) -> NodeView? {
        nodes[id]
    }

    /// The valid, unrevoked node whose identity key is `keyID` (receiver rule 4).
    public func byKeyID(_ keyID: KeyID) -> NodeView? {
        byKey[keyID].flatMap { nodes[$0] }
    }

    /// Every valid node, ordered by node id.
    public func allNodes() -> [NodeView] {
        nodes.values.sorted { $0.record.nodeID.utf8.lexicographicallyPrecedes($1.record.nodeID.utf8) }
    }

    /// The newest valid epoch key of a valid node.
    public func currentEpochKey(_ nodeID: String) -> PublishedEpochKey? {
        nodes[nodeID] == nil ? nil : epochs[nodeID]
    }

    /// The scope record's hubs that are valid nodes, in its order.
    public func hubs() -> [NodeView] {
        (scopeRecord?.hubs ?? []).compactMap { nodes[$0] }
    }

    /// The valid nodes allowed to hold `role`.
    public func holdersAllowed(_ role: String) -> [NodeView] {
        allNodes().filter { $0.record.rolesAllowed.contains(role) }
    }

    /// Whether `keyID` is a valid, unrevoked admin key.
    public func isAdmin(_ keyID: KeyID) -> Bool {
        admins[keyID] != nil
    }

    /// Whether `keyID` has a valid root-signed admin record (A1, A2), revoked
    /// or not: what the root may name when it revokes an admin.
    public func isKnownAdmin(_ keyID: KeyID) -> Bool {
        known[keyID] != nil
    }

    /// Whether `name` is the key id hex of a root-signed admin, revoked or
    /// not: that admin's inbox (N4).
    public func inboxOfAdmin(_ name: String) -> Bool {
        known.keys.contains { $0.description == name }
    }

    /// The NATS users of the valid admins, sorted.
    public func adminNATSUsers() -> [String] {
        admins.values.map(\.record.natsUser).filter { !$0.isEmpty }.sorted()
    }

    /// Whether `keyID` has a valid revocation.
    public func isRevoked(_ keyID: KeyID) -> Bool {
        revoked[keyID] != nil
    }

    /// The valid revocation records, one per revoked key, ordered by key id.
    public func revocations() -> [TMRevocationRecord] {
        revoked.keys.sorted().compactMap { revoked[$0] }
    }

    /// Whether any valid revocation names the NATS user or the mailbox. A key
    /// can have several, and `revocations()` shows one of them.
    public func revocationNames(natsUser: String, mailbox: String) -> Bool {
        namedUsers.contains(natsUser) || namedMailboxes.contains(mailbox)
    }

    mutating func addNamed(_ rv: TMRevocationRecord) {
        if !rv.natsUser.isEmpty {
            namedUsers.insert(rv.natsUser)
        }
        if !rv.mailbox.isEmpty {
            namedMailboxes.insert(rv.mailbox)
        }
    }

    /// The scheduler claim of a valid host. Nil: there is none, which counts
    /// like a claim without a role.
    public func claim(_ hostNode: String) -> HostClaim? {
        claims[hostNode]
    }

    /// Every host's scheduler claim, ordered by node id.
    public func allClaims() -> [HostClaim] {
        claims.values.sorted { $0.hostNode.utf8.lexicographicallyPrecedes($1.hostNode.utf8) }
    }

    mutating func addNode(_ record: TMNodeRecord, publicKey: IdentityPublicKey) {
        let view = NodeView(record: record, keyID: publicKey.keyID, publicKey: publicKey)
        nodes[record.nodeID] = view
        byKey[view.keyID] = record.nodeID
    }

    /// Keeps the newer of `e` and the node's current key. Equal created_at:
    /// the greater epoch_key_id, so every reader picks the same one.
    mutating func offerEpochKey(_ e: TMEpochKeyRecord) {
        guard let id = KeyID(bytes: e.epochKeyID) else {
            return
        }
        if let cur = epochs[e.nodeID],
           cur.createdAtUnixMs > e.createdAtUnixMs
            || (cur.createdAtUnixMs == e.createdAtUnixMs && cur.epochKeyID >= id) {
            return
        }
        epochs[e.nodeID] = PublishedEpochKey(
            nodeID: e.nodeID,
            epochKeyID: id,
            publicKey: e.publicKey,
            createdAtUnixMs: e.createdAtUnixMs)
    }
}
