import Foundation
import ThalmeshMessaging

@testable import ThalmeshIdentity

/// Loads the shared vectors from identity/testdata, found relative to this file.
enum VectorFiles {
    static let testdata: URL = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent()  // ThalmeshIdentityTests
        .deletingLastPathComponent()  // Tests
        .deletingLastPathComponent()  // swift
        .deletingLastPathComponent()  // identity
        .appendingPathComponent("testdata")

    static func load<T: Decodable>(_ path: String, as type: T.Type) throws -> T {
        let data = try Data(contentsOf: testdata.appendingPathComponent(path))
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: data)
    }
}

/// Hex helpers for tests; a bad digit fails the test run loudly.
func hex(_ s: String) -> Data {
    guard let d = Data(hex: s) else {
        fatalError("bad hex in vector: \(s)")
    }
    return d
}

func signedRecord(_ s: String) throws -> TMSignedRecord {
    try TMSignedRecord(serializedBytes: hex(s))
}

/// A signer that returns a fixed signature, for the seal vectors.
struct FixedSignatureSigner: IdentitySigner {
    let publicKey: IdentityPublicKey
    let signature: Data

    func sign(context: String, message: Data) throws -> Data {
        signature
    }
}

struct OneKey: EpochKeyProvider {
    let key: EpochKey

    func epochKey(id: KeyID) -> EpochKey? {
        id == key.id ? key : nil
    }
}
