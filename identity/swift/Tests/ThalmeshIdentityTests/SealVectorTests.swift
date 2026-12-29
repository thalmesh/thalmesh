import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

private struct SealFile: Decodable {
    struct Recipient: Decodable {
        let epochKeyId: String
        let publicKey: String
    }
    struct Seal: Decodable {
        let name: String
        let body: String
        let recipients: [Recipient]
        let signerPublicKey: String
        let bodySignature: String
        let contentKey: String
        let nonce: String
        let ephemeral: [String]
        let sizeBucket: Int
        let headerAad: String
        let envelope: String
    }
    struct Refusal: Decodable {
        let name: String
        let body: String
        let reason: String
    }
    struct Open: Decodable {
        let name: String
        let envelope: String
        let epochPrivateScalar: String
        let rosterRecords: [String]
        let ok: Bool
        let rule: Int?
        let signerNode: String?
        let body: String?
    }
    let seals: [Seal]
    let refusals: [Refusal]
    let opens: [Open]
}

private struct RosterRoot: Decodable {
    let scope: String
    let rootPublicKey: String
    let nowUnixMs: Int64
}

final class SealVectorTests: XCTestCase {
    func testSealIsByteIdentical() throws {
        let file = try VectorFiles.load("seal/seal.json", as: SealFile.self)
        XCTAssertFalse(file.seals.isEmpty)
        for c in file.seals {
            let signer = FixedSignatureSigner(
                publicKey: try IdentityPublicKey(sec1: hex(c.signerPublicKey)),
                signature: hex(c.bodySignature))
            let recipients = try c.recipients.map {
                SealRecipient(epochKeyID: try XCTUnwrap(KeyID(hex: $0.epochKeyId)), publicKey: hex($0.publicKey))
            }
            let randoms = SealRandoms(
                contentKey: hex(c.contentKey), nonce: hex(c.nonce), ephemeral: c.ephemeral.map(hex))
            let body = hex(c.body)
            let env = try Sealer.seal(
                body: body, header: try Sealer.header(for: body), recipients: recipients, signer: signer,
                randoms: randoms)
            XCTAssertEqual(env.header.sizeBucket.rawValue, c.sizeBucket, c.name)
            XCTAssertEqual(try HeaderBinding.aad(env.header).hexString, c.headerAad, c.name)
            XCTAssertEqual(try env.serializedData().hexString, c.envelope, c.name)
        }
    }

    func testRefusals() throws {
        let file = try VectorFiles.load("seal/seal.json", as: SealFile.self)
        XCTAssertFalse(file.refusals.isEmpty)
        let signer = SoftwareSigner()
        let recipient = EpochKey.generate(nowUnixMs: 0)
        let rcp = SealRecipient(epochKeyID: recipient.id, publicKey: recipient.publicKey)
        for c in file.refusals {
            let want: IdentityError = c.reason == "too_large" ? .tooLarge : .sender
            XCTAssertThrowsError(try Sealer.seal(body: hex(c.body), recipients: [rcp], signer: signer), c.name) {
                XCTAssertEqual($0 as? IdentityError, want, c.name)
            }
        }
    }

    func testOpenCases() throws {
        let file = try VectorFiles.load("seal/seal.json", as: SealFile.self)
        let rosterFile = try VectorFiles.load("roster/roster.json", as: RosterRoot.self)
        let root = RootKey(scope: rosterFile.scope, publicKey: try IdentityPublicKey(sec1: hex(rosterFile.rootPublicKey)))
        XCTAssertFalse(file.opens.isEmpty)
        for c in file.opens {
            let records = try c.rosterRecords.map(signedRecord)
            let roster = Roster.load(root: root, records: records, now: rosterFile.nowUnixMs).roster
            let env = try TMEnvelope(serializedBytes: hex(c.envelope))
            let keys = OneKey(key: try EpochKey(scalar: hex(c.epochPrivateScalar), createdAtUnixMs: 0))
            do {
                let opened = try Opener.open(env, keys: keys, roster: roster)
                XCTAssertTrue(c.ok, "\(c.name): opened but a rule was expected")
                XCTAssertEqual(opened.signerNode, c.signerNode, c.name)
                XCTAssertEqual(opened.bodyBytes.hexString, c.body, c.name)
            } catch let e as RuleError {
                XCTAssertFalse(c.ok, "\(c.name): \(e)")
                XCTAssertEqual(e.rule, c.rule, c.name)
            }
        }
    }
}
