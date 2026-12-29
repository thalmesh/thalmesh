import CryptoKit
import XCTest

@testable import ThalmeshIdentity

private struct KeysFile: Decodable {
    struct Signing: Decodable {
        let name: String
        let privateScalar: String
        let publicKey: String
        let keyId: String
    }
    struct Epoch: Decodable {
        let privateScalar: String
        let publicKey: String
        let epochKeyId: String
    }
    struct Signature: Decodable {
        let name: String
        let publicKey: String
        let context: String
        let message: String
        let signature: String
        let valid: Bool
    }
    let signing: [Signing]
    let epoch: [Epoch]
    let signatures: [Signature]
}

final class KeysVectorTests: XCTestCase {
    private func vectors() throws -> KeysFile {
        try VectorFiles.load("keys/keys.json", as: KeysFile.self)
    }

    func testSigningKeys() throws {
        for k in try vectors().signing {
            let signer = try SoftwareSigner(scalar: hex(k.privateScalar))
            XCTAssertEqual(signer.publicKey.sec1.hexString, k.publicKey, k.name)
            XCTAssertEqual(signer.publicKey.keyID.description, k.keyId, k.name)
            XCTAssertEqual(KeyID.identity(publicKey: hex(k.publicKey)).description, k.keyId, k.name)
        }
    }

    func testEpochKeys() throws {
        for k in try vectors().epoch {
            let key = try EpochKey(scalar: hex(k.privateScalar), createdAtUnixMs: 0)
            XCTAssertEqual(key.publicKey.hexString, k.publicKey)
            XCTAssertEqual(key.id.description, k.epochKeyId)
        }
    }

    func testSignatureCases() throws {
        for c in try vectors().signatures {
            let pub = try IdentityPublicKey(sec1: hex(c.publicKey))
            let ok = pub.verify(context: c.context, message: hex(c.message), signature: hex(c.signature))
            XCTAssertEqual(ok, c.valid, c.name)
        }
    }

    /// Records whether CryptoKit itself accepts a high-S signature (the library
    /// normalises before verifying either way).
    func testCryptoKitAndHighS() throws {
        let c = try XCTUnwrap(try vectors().signatures.first { $0.name.hasPrefix("high S") })
        let pub = try P256.Signing.PublicKey(x963Representation: hex(c.publicKey))
        let sig = try P256.Signing.ECDSASignature(rawRepresentation: hex(c.signature))
        let input = SignatureCodec.input(context: c.context, message: hex(c.message))
        print("CryptoKit accepts high-S directly: \(pub.isValidSignature(sig, for: input))")
    }

    func testSignerEmitsLowSAndVerifies() throws {
        let signer = SoftwareSigner()
        for i in 0..<50 {
            let msg = Data("message \(i)".utf8)
            let sig = try signer.sign(context: "thalmesh.v1.SignedBody", message: msg)
            XCTAssertEqual(sig.count, 64)
            XCTAssertEqual(try SignatureCodec.normalize(sig), sig, "low S")
            XCTAssertTrue(signer.publicKey.verify(context: "thalmesh.v1.SignedBody", message: msg, signature: sig))
        }
    }

    func testLowSFlipsHighS() throws {
        let c = try XCTUnwrap(try vectors().signatures.first { $0.name.hasPrefix("high S") })
        let low = try XCTUnwrap(try vectors().signatures.first { $0.name.hasPrefix("low S") })
        XCTAssertEqual(try SignatureCodec.normalize(hex(c.signature)).hexString, low.signature)
        XCTAssertEqual(try SignatureCodec.normalize(hex(low.signature)).hexString, low.signature)
    }
}
