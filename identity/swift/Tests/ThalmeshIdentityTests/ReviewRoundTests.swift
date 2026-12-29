import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

/// An epoch key provider that hands out one key whatever id is asked for.
private struct AnyIdProvider: EpochKeyProvider {
    let key: EpochKey

    func epochKey(id: KeyID) -> EpochKey? {
        key
    }
}

final class ReviewRoundTests: XCTestCase {
    private func revocation(
        _ signer: KeyID?, node: String = "", user: String = "", mailbox: String = "", tag: UInt8 = 0
    ) throws -> CheckedRevocation {
        var rv = TMRevocationRecord()
        rv.keyID = Data(repeating: 9, count: 16)
        rv.nodeID = node
        rv.natsUser = user
        rv.mailbox = mailbox
        var sr = TMSignedRecord()
        sr.record = try rv.serializedData() + Data([tag])
        let target = try XCTUnwrap(KeyID(bytes: rv.keyID))
        return CheckedRevocation(
            parsed: Parsed(index: 0, sr: sr, signer: signer ?? target, msg: rv), target: target, admin: signer)
    }

    func testRevocationChoiceIsDeterministic() throws {
        let admin = try XCTUnwrap(KeyID(bytes: Data(repeating: 1, count: 16)))
        let byRoot = try revocation(nil)
        let byAdminFull = try revocation(admin, node: "n", user: "U", mailbox: "m")
        XCTAssertTrue(byRoot.better(than: byAdminFull), "root-signed first")
        XCTAssertFalse(byAdminFull.better(than: byRoot))
        let two = try revocation(admin, node: "n", user: "U")
        let one = try revocation(admin, node: "n")
        XCTAssertTrue(byAdminFull.better(than: two), "more fields first")
        XCTAssertTrue(two.better(than: one))
        let small = try revocation(admin, node: "n", tag: 1)
        let large = try revocation(admin, node: "n", tag: 2)
        XCTAssertTrue(small.better(than: large), "smaller bytes last")
        XCTAssertFalse(large.better(than: small))
    }

    func testSealRefusesRecipientWithWrongEpochKeyID() throws {
        var b = TMBody()
        b.envelopeID = Data(repeating: 3, count: 16)
        b.scope = "scope-a"
        b.node = "node-a"
        b.sentAtUnixMs = 1_800_000_000_000
        let key = EpochKey.generate(nowUnixMs: 1)
        let other = EpochKey.generate(nowUnixMs: 1)
        let wrong = SealRecipient(epochKeyID: other.id, publicKey: key.publicKey)
        XCTAssertThrowsError(try Sealer.seal(body: b.serializedData(), recipients: [wrong], signer: SoftwareSigner()))
    }

    func testOpenerDoesNotTrustTheProvider() throws {
        let key = EpochKey.generate(nowUnixMs: 1)
        let other = EpochKey.generate(nowUnixMs: 1)
        var env = TMEnvelope()
        env.header.schemaMajor = 1
        env.header.scope = "scope-a"
        env.header.envelopeID = Data(repeating: 3, count: 16)
        env.header.sizeBucket = .sizeBucket1K
        env.payload.suite = .hpkeP256Sha256Aes256Gcm
        env.payload.nonce = Data(count: 12)
        var wrap = TMRecipientWrap()
        wrap.epochKeyID = key.id.bytes
        env.payload.recipients = [wrap]
        let roster = Roster.load(
            root: RootKey(scope: "scope-a", publicKey: SoftwareSigner().publicKey), records: [], now: 1).roster
        XCTAssertThrowsError(try Opener.open(env, keys: AnyIdProvider(key: other), roster: roster)) {
            XCTAssertEqual(($0 as? RuleError)?.rule, 3)
            XCTAssertTrue("\($0)".contains("no wrap for a key we hold"), "\($0)")
        }
    }
}
