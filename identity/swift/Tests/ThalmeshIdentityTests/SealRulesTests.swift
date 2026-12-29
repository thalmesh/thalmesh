import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

/// A signer that returns the high-S twin of a real signature, as a Secure
/// Enclave key does about half the time.
private struct HighSSigner: IdentitySigner {
    let inner: SoftwareSigner
    var publicKey: IdentityPublicKey { inner.publicKey }

    func sign(context: String, message: Data) throws -> Data {
        let low = try inner.sign(context: context, message: message)
        // s' = n - s
        let order = Array(hex("ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551"))
        let s = Array(low.suffix(32))
        var out = [UInt8](repeating: 0, count: 32)
        var borrow = 0
        for i in stride(from: 31, through: 0, by: -1) {
            var d = Int(order[i]) - Int(s[i]) - borrow
            borrow = d < 0 ? 1 : 0
            if d < 0 {
                d += 256
            }
            out[i] = UInt8(d)
        }
        return low.prefix(32) + Data(out)
    }
}

private struct BadFormSigner: IdentitySigner {
    let publicKey = SoftwareSigner().publicKey
    let signature: Data

    func sign(context: String, message: Data) throws -> Data {
        signature
    }
}

final class SealRulesTests: XCTestCase {
    private let sentAt: Int64 = 1_800_000_000_000

    private func body(expires: Int64 = 0, sentAt: Int64? = nil) throws -> Data {
        var b = TMBody()
        b.envelopeID = Data(repeating: 3, count: 16)
        b.scope = "scope-a"
        b.node = "node-a"
        b.sentAtUnixMs = sentAt ?? self.sentAt
        b.expiresAtUnixMs = expires
        return try b.serializedData()
    }

    private func recipient() -> SealRecipient {
        let k = EpochKey.generate(nowUnixMs: 0)
        return SealRecipient(epochKeyID: k.id, publicKey: k.publicKey)
    }

    func testHeaderExpiryNeverTraps() {
        XCTAssertEqual(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: 0), 0)
        XCTAssertEqual(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: 1), 60_000)
        XCTAssertEqual(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: 60_000), 60_000)
        XCTAssertNil(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: -1))
        XCTAssertNil(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: Int64.min))
        XCTAssertNil(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: Int64.max))
        XCTAssertNil(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: Int64.max - 59_999 + 1))
        XCTAssertNotNil(HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: Int64.max - 59_999))
    }

    func testSenderRules() throws {
        let signer = SoftwareSigner()
        let max = Sealer.maxLifeMs
        _ = try Sealer.seal(body: body(expires: sentAt + max), recipients: [recipient()], signer: signer)
        for bad in [try body(expires: sentAt + max + 1), try body(expires: sentAt - 1), try body(sentAt: 0),
                    try body(expires: Int64.max), try body(expires: Int64.min)] {
            XCTAssertThrowsError(try Sealer.seal(body: bad, recipients: [recipient()], signer: signer)) {
                XCTAssertEqual($0 as? IdentityError, .sender)
            }
        }
    }

    func testHighSSignerIsNormalisedAndFormIsChecked() throws {
        let inner = SoftwareSigner()
        let k = EpochKey.generate(nowUnixMs: 0)
        let env = try Sealer.seal(
            body: body(), recipients: [SealRecipient(epochKeyID: k.id, publicKey: k.publicKey)],
            signer: HighSSigner(inner: inner))
        XCTAssertEqual(env.header.scope, "scope-a")
        let message = Data("m".utf8)
        let signed = try HighSSigner(inner: inner).signNormalized(context: "c", message: message)
        XCTAssertNotEqual(signed.suffix(32), Data(repeating: 0, count: 32))
        XCTAssertTrue(inner.publicKey.verify(context: "c", message: message, signature: signed))
        XCTAssertEqual(try SignatureCodec.normalize(signed), signed, "already low S")
        for bad in [Data(count: 63), Data(count: 64), Data(repeating: 0xff, count: 64)] {
            XCTAssertThrowsError(try BadFormSigner(signature: bad).signNormalized(context: "c", message: message))
        }
    }

    func testHeaderAADRefusesUnknownBucket() {
        var h = TMRoutingHeader()
        h.schemaMajor = 1
        h.scope = "scope-a"
        h.envelopeID = Data(count: 16)
        h.sizeBucket = .UNRECOGNIZED(257)
        XCTAssertThrowsError(try HeaderBinding.aad(h))
        h.sizeBucket = .sizeBucket1K
        XCTAssertNoThrow(try HeaderBinding.aad(h))
        h.scope = "Bad Scope"
        XCTAssertThrowsError(try HeaderBinding.aad(h))
    }
}
