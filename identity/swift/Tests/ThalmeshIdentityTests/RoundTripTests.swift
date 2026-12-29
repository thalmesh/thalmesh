import CryptoKit
import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

/// Random keys end to end: roster records, epoch keys, seal and open, rotation.
final class RoundTripTests: XCTestCase {
    private let scope = "scope-a"
    private let now: Int64 = 1_800_000_000_000

    private func node(_ id: String, key: IdentityPublicKey) -> TMNodeRecord {
        var n = TMNodeRecord()
        n.scope = scope
        n.nodeID = id
        n.kind = .node
        n.identityPublicKey = key.sec1
        n.keyID = key.keyID.bytes
        n.mailbox = "mailbox" + String(repeating: "a", count: 8)
        n.natsUser = "U" + String(repeating: "A", count: 55)
        n.enrolledAtUnixMs = now - 1000
        return n
    }

    func testSealOpenWithRandomKeys() throws {
        let root = SoftwareSigner()
        let admin = SoftwareSigner()
        let sender = SoftwareSigner()
        let epoch = EpochKey.generate(nowUnixMs: now)
        var adminRecord = TMAdminRecord()
        adminRecord.scope = scope
        adminRecord.adminPublicKey = admin.publicKey.sec1
        adminRecord.keyID = admin.publicKey.keyID.bytes
        var scopeRecord = TMScopeRecord()
        scopeRecord.scope = scope
        scopeRecord.rootPublicKey = root.publicKey.sec1
        scopeRecord.version = 1
        let records = [
            try RosterRecord.sign(signer: root, type: .scope, message: scopeRecord),
            try RosterRecord.sign(signer: root, type: .admin, message: adminRecord),
            try RosterRecord.sign(signer: admin, type: .node, message: node("node-a", key: sender.publicKey)),
            try EpochRotation.record(signer: sender, scope: scope, nodeID: "node-a", key: epoch),
        ]
        let (roster, rejected) = Roster.load(
            root: RootKey(scope: scope, publicKey: root.publicKey), records: records, now: now)
        XCTAssertTrue(rejected.isEmpty, "\(rejected)")
        let current = try XCTUnwrap(roster.currentEpochKey("node-a"))
        XCTAssertEqual(current.epochKeyID, epoch.id)

        var body = TMBody()
        body.envelopeID = Data(repeating: 7, count: 16)
        body.scope = scope
        body.node = "node-a"
        body.kind = "test"
        body.sentAtUnixMs = now
        body.payload = Data(count: 5000)
        let env = try Sealer.seal(
            body: try body.serializedData(),
            recipients: [SealRecipient(epochKeyID: current.epochKeyID, publicKey: current.publicKey)],
            signer: sender)
        XCTAssertEqual(env.header.sizeBucket, .sizeBucket16K)
        let opened = try Opener.open(env, keys: OneKey(key: epoch), roster: roster)
        XCTAssertEqual(opened.signerNode, "node-a")
        XCTAssertEqual(opened.body.payload.count, 5000)
    }

    func testPaddingBuckets() throws {
        for payload in [0, 900, 1000, 1010, 1018, 1019, 1020, 4000, 16000, 65000] {
            var body = TMBody()
            body.payload = Data(count: payload)
            var sb = TMSignedBody()
            sb.body = try body.serializedData()
            sb.signature = TMSignature.with {
                $0.algorithm = .ecdsaP256Sha256
                $0.keyID = Data(count: 16)
                $0.value = Data(count: 64)
            }
            let (padded, bucket) = try SizeBuckets.pad(sb)
            XCTAssertEqual(padded.count, SizeBuckets.size(of: bucket), "payload \(payload)")
            let back = try TMSignedBody(serializedBytes: padded)
            XCTAssertEqual(back.body, sb.body)
        }
        var huge = TMSignedBody()
        huge.body = Data(count: 70_000)
        XCTAssertThrowsError(try SizeBuckets.pad(huge))
    }

    func testRotationRules() throws {
        let day: Int64 = 24 * 3_600_000
        func key(_ createdDaysAgo: Int64, supersededDaysAgo: Int64 = 0) -> EpochKey {
            EpochKey(
                privateKey: P256.KeyAgreement.PrivateKey(),
                createdAtUnixMs: now - createdDaysAgo * day,
                supersededAtUnixMs: supersededDaysAgo == 0 ? 0 : now - supersededDaysAgo * day)
        }
        let oldest = key(20, supersededDaysAgo: 19), middle = key(10, supersededDaysAgo: 9), newest = key(1)
        XCTAssertEqual(Set(EpochRotation.deletable([newest, oldest, middle], now: now)), [oldest.id, middle.id])
        XCTAssertEqual(EpochRotation.deletable([newest], now: now), [])
        // Counted from superseded_at, not from the successor's created_at.
        XCTAssertEqual(EpochRotation.deletable([key(20, supersededDaysAgo: 7), key(1)], now: now), [])
        XCTAssertEqual(EpochRotation.deletable([key(20), key(1)], now: now), [], "successor never published")
        XCTAssertTrue(EpochRotation.due([], now: now, intervalMs: EpochRotation.nodeIntervalMs))
        XCTAssertTrue(EpochRotation.due([newest], now: now, intervalMs: EpochRotation.nodeIntervalMs))
        XCTAssertFalse(EpochRotation.due([key(0)], now: now, intervalMs: EpochRotation.nodeIntervalMs))
        XCTAssertTrue(EpochRotation.due([key(0)], now: now + 7 * 3_600_000, intervalMs: EpochRotation.appIntervalMs))
        XCTAssertEqual(EpochRotation.age(createdAtUnixMs: now - day, now: now), day)
    }

    func testEpochKeyStorageRoundTrip() throws {
        let k = EpochKey.generate(nowUnixMs: now)
        let again = try EpochKey(scalar: k.rawRepresentation, createdAtUnixMs: now)
        XCTAssertEqual(again.id, k.id)
        XCTAssertTrue(k.pemRepresentation.hasPrefix("-----BEGIN PRIVATE KEY-----"))
    }
}
