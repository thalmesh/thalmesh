import Foundation
import ThalmeshMessaging

@testable import ThalmeshClient
@testable import ThalmeshIdentity

/// The time every receiver test starts at.
let t0: Int64 = 1_800_000_000_000

/// A node of the test scope: an identity key, an epoch key and a mailbox.
struct Peer {
    let id: String
    let mailbox: String
    let signer = SoftwareSigner()
    let epoch = EpochKey.generate(nowUnixMs: t0)

    init(_ id: String, mailbox: String) {
        self.id = id
        self.mailbox = mailbox
    }
}

/// An epoch key provider that holds one key.
struct OneKey: EpochKeyProvider {
    let key: EpochKey

    func epochKey(id: KeyID) -> EpochKey? {
        id == key.id ? key : nil
    }
}

/// What a sender puts on the wire.
struct Sealed {
    let payload: Data
    let subject: String
    let envelopeID: Data
}

/// What a test message says; everything else is filled in.
struct Msg {
    var sender: String = "node-a"
    var lane = "chat"
    var seq: UInt64 = 0
    var unordered = false
    var kind = TMKinds.tabSay
    var sentAt = t0
    var expiresAt: Int64 = 0
    var size = 10
    var id: UInt8 = 0
    var role: String?
    var mailbox: String?
    var payload: Data?
    var originID = ""
}

/// A scope with a root, an admin and three nodes: `node-a` and `node-c` send, `node-b` receives.
final class Fixture {
    let scope = "scope-a"
    let root = SoftwareSigner()
    let admin = SoftwareSigner()
    let peers = [
        Peer("node-a", mailbox: "mbxdevicea001"),
        Peer("node-b", mailbox: "mbxdeviceb001"),
        Peer("node-c", mailbox: "mbxdevicec001"),
    ]
    private var counter: UInt64 = 0
    private(set) lazy var current: Roster = try! roster()

    func peer(_ id: String) -> Peer {
        peers.first { $0.id == id }!
    }

    var receiver: Peer {
        peer("node-b")
    }

    var keys: OneKey {
        OneKey(key: receiver.epoch)
    }

    func node(_ p: Peer, index: Int) -> TMNodeRecord {
        TMNodeRecord.with {
            $0.scope = scope
            $0.nodeID = p.id
            $0.kind = .node
            $0.identityPublicKey = p.signer.publicKey.sec1
            $0.keyID = p.signer.publicKey.keyID.bytes
            $0.mailbox = p.mailbox
            $0.natsUser = "U" + String(repeating: String(UnicodeScalar(UInt8(65 + index))), count: 55)
            $0.enrolledAtUnixMs = t0 - 1000
        }
    }

    /// The verified roster of the scope. `revoked` names nodes the admin has revoked; `publishing` names senders
    /// that publish an epoch key as well (the receiver always does); `extra` records may make others invalid.
    func roster(
        revoked: [String] = [], publishing: [String] = [], extra: [TMSignedRecord] = []
    ) throws -> Roster {
        var records = [
            try RosterRecord.sign(signer: root, type: .scope, message: TMScopeRecord.with {
                $0.scope = scope
                $0.rootPublicKey = root.publicKey.sec1
                $0.version = 1
            }),
            try RosterRecord.sign(signer: root, type: .admin, message: TMAdminRecord.with {
                $0.scope = scope
                $0.adminPublicKey = admin.publicKey.sec1
                $0.keyID = admin.publicKey.keyID.bytes
            }),
        ]
        for (index, p) in peers.enumerated() {
            records.append(try RosterRecord.sign(signer: admin, type: .node, message: node(p, index: index)))
        }
        records.append(try EpochRotation.record(
            signer: receiver.signer, scope: scope, nodeID: receiver.id, key: receiver.epoch))
        for id in publishing {
            records.append(try EpochRotation.record(
                signer: peer(id).signer, scope: scope, nodeID: id, key: peer(id).epoch))
        }
        for id in revoked {
            records.append(try RosterRecord.sign(signer: admin, type: .revocation, message: TMRevocationRecord.with {
                $0.scope = scope
                $0.keyID = peer(id).signer.publicKey.keyID.bytes
            }))
        }
        records += extra
        let loaded = Roster.load(
            root: RootKey(scope: scope, publicKey: root.publicKey), records: records, now: t0)
        // A revoked node's epoch key record is rejected along with its node record.
        let withEpochKey = revoked.filter { publishing.contains($0) || $0 == receiver.id }
        precondition(
            !extra.isEmpty || loaded.rejected.count == revoked.count + withEpochKey.count, "\(loaded.rejected)")
        return loaded.roster
    }

    /// The Body of `m`, addressed to the receiver (or to `m.role`).
    func body(_ m: Msg) -> TMBody {
        counter &+= 1
        return TMBody.with {
            $0.envelopeID = m.id == 0
                ? Data(count: 8) + withUnsafeBytes(of: counter.bigEndian) { Data($0) }
                : Data(repeating: m.id, count: 16)
            $0.scope = scope
            $0.destination = TMDestination.with {
                if let role = m.role {
                    $0.role = role
                } else {
                    $0.mailbox = m.mailbox ?? receiver.mailbox
                }
            }
            $0.node = m.sender
            $0.lane = m.lane
            $0.seq = m.unordered ? 0 : m.seq
            $0.unordered = m.unordered
            $0.sentAtUnixMs = m.sentAt
            $0.expiresAtUnixMs = m.expiresAt
            $0.kind = m.kind
            $0.payload = m.payload ?? Data(count: m.size)
            $0.originID = m.originID
        }
    }

    /// Seals `m` with the real sealer, from `m.sender` to the receiver's current epoch key.
    func seal(_ m: Msg, signedBy signer: (any IdentitySigner)? = nil) throws -> Sealed {
        let b = body(m)
        let target = current.currentEpochKey(receiver.id)!
        let env = try Sealer.seal(
            body: try b.serializedData(),
            recipients: [SealRecipient(epochKeyID: target.epochKeyID, publicKey: target.publicKey)],
            signer: signer ?? peer(m.sender).signer)
        return try wire(env, b, subject: subject(for: m))
    }

    /// Seals a Body the sealer would refuse (for example a negative sent_at), or one with a doctored header.
    func sealUnchecked(_ m: Msg, header edit: (inout TMRoutingHeader) -> Void = { _ in }) throws -> Sealed {
        let b = body(m)
        var header = TMRoutingHeader.with {
            $0.schemaMajor = 1
            $0.scope = scope
            $0.envelopeID = b.envelopeID
        }
        edit(&header)
        let target = current.currentEpochKey(receiver.id)!
        let env = try Sealer.seal(
            body: try b.serializedData(),
            header: header,
            recipients: [SealRecipient(epochKeyID: target.epochKeyID, publicKey: target.publicKey)],
            signer: peer(m.sender).signer,
            randoms: SealRandoms.generate(recipients: 1))
        return try wire(env, b, subject: subject(for: m))
    }

    /// The subject `m` is published on.
    func subject(for m: Msg) throws -> String {
        if let role = m.role {
            return try TMSubjects.roleMailbox(scope: scope, role: role)
        }
        return try TMSubjects.nodeMailbox(scope: scope, mailbox: m.mailbox ?? receiver.mailbox)
    }

    func wire(_ env: TMEnvelope, _ body: TMBody, subject: String) throws -> Sealed {
        Sealed(payload: try env.serializedData(), subject: subject, envelopeID: body.envelopeID)
    }
}
