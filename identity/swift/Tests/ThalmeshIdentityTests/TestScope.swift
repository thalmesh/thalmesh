import CryptoKit
import Foundation
import ThalmeshMessaging

@testable import ThalmeshIdentity

/// A scope for tests: root, one admin, and hub-a enrolled as its hub.
struct TestScope {
    let root = SoftwareSigner()
    let admin = SoftwareSigner()
    let records: [TMSignedRecord]

    init() throws {
        let root = self.root
        let admin = self.admin
        let hub = P256.Signing.PrivateKey()
        let hubKey = try IdentityPublicKey(sec1: hub.publicKey.x963Representation)
        records = [
            try RosterRecord.sign(signer: root, type: .scope, message: TMScopeRecord.with {
                $0.scope = "scope-a"
                $0.rootPublicKey = root.publicKey.sec1
                $0.hubs = ["hub-a"]
                $0.version = 1
            }),
            try RosterRecord.sign(signer: root, type: .admin, message: TMAdminRecord.with {
                $0.scope = "scope-a"
                $0.adminPublicKey = admin.publicKey.sec1
                $0.keyID = admin.publicKey.keyID.bytes
            }),
            try RosterRecord.sign(signer: admin, type: .node, message: TMNodeRecord.with {
                $0.scope = "scope-a"
                $0.nodeID = "hub-a"
                $0.kind = .node
                $0.identityPublicKey = hubKey.sec1
                $0.keyID = hubKey.keyID.bytes
                $0.mailbox = "hubmailboxaaaaaaaaaa"
                $0.natsUser = "U" + String(repeating: "H", count: 55)
                $0.rolesAllowed = ["hub"]
                $0.hubLeafUrls = ["tls://hub-a.invalid:7422"]
            }),
        ]
    }

    func roster(extra: [TMSignedRecord] = []) -> Roster {
        Roster.load(root: RootKey(scope: "scope-a", publicKey: root.publicKey), records: records + extra, now: 0).roster
    }
}
