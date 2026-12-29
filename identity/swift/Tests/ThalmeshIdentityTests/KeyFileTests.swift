import CryptoKit
import Foundation
import XCTest

@testable import ThalmeshIdentity

/// Key files across languages: every language writes the keys of
/// keyfiles/expected.json to keyfiles/<lang>/ in the contract's layout
/// (identity.key as PKCS#8 PEM; epoch/<epoch_key_id>.key with .created and
/// .superseded sidecars) and loads the files of every language.
/// Set THALMESH_WRITE_KEYFILES=1 to (re)write keyfiles/swift.
final class KeyFileTests: XCTestCase {
    private struct Expected: Decodable {
        let identityPrivateScalar: String
        let identityKeyId: String
        let epochPrivateScalar: String
        let epochKeyId: String
        let epochCreatedAtUnixMs: Int64
        let epochSupersededAtUnixMs: Int64
    }

    private let root = VectorFiles.testdata.appendingPathComponent("keyfiles")

    private func expected() throws -> Expected {
        try VectorFiles.load("keyfiles/expected.json", as: Expected.self)
    }

    func testWritesAndReloadsItsOwnKeyFiles() throws {
        let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("thalmesh-keyfiles-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: tmp) }
        try write(to: tmp)
        try check(tmp)
        if ProcessInfo.processInfo.environment["THALMESH_WRITE_KEYFILES"] == "1" {
            try write(to: root.appendingPathComponent("swift"))
        }
    }

    func testLoadsTheKeyFilesOfEveryLanguage() throws {
        let dirs = try FileManager.default.contentsOfDirectory(at: root, includingPropertiesForKeys: [.isDirectoryKey])
            .filter { (try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true }
        XCTAssertTrue(dirs.contains { $0.lastPathComponent == "go" })
        for dir in dirs {
            try check(dir)
        }
    }

    private func write(to dir: URL) throws {
        let e = try expected()
        let fm = FileManager.default
        let epochDir = dir.appendingPathComponent("epoch")
        try fm.createDirectory(at: epochDir, withIntermediateDirectories: true)
        let id = try P256.Signing.PrivateKey(rawRepresentation: hex(e.identityPrivateScalar))
        try secret(id.pemRepresentation + "\n", dir.appendingPathComponent("identity.key"))
        let ep = try P256.KeyAgreement.PrivateKey(rawRepresentation: hex(e.epochPrivateScalar))
        let name = KeyID.epoch(publicKey: ep.publicKey.x963Representation).description
        try secret("\(e.epochCreatedAtUnixMs)\n", epochDir.appendingPathComponent(name + ".created"))
        try secret("\(e.epochSupersededAtUnixMs)\n", epochDir.appendingPathComponent(name + ".superseded"))
        try secret(ep.pemRepresentation + "\n", epochDir.appendingPathComponent(name + ".key"))
    }

    private func secret(_ text: String, _ url: URL) throws {
        try Data(text.utf8).write(to: url, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }

    private func check(_ dir: URL) throws {
        let e = try expected()
        let pem = try String(contentsOf: dir.appendingPathComponent("identity.key"), encoding: .utf8)
        let id = try P256.Signing.PrivateKey(pemRepresentation: pem)
        XCTAssertEqual(KeyID.identity(publicKey: id.publicKey.x963Representation).description, e.identityKeyId, dir.path)
        let epochDir = dir.appendingPathComponent("epoch")
        let keyFile = epochDir.appendingPathComponent(e.epochKeyId + ".key")
        let ep = try P256.KeyAgreement.PrivateKey(pemRepresentation: String(contentsOf: keyFile, encoding: .utf8))
        XCTAssertEqual(KeyID.epoch(publicKey: ep.publicKey.x963Representation).description, e.epochKeyId, dir.path)
        XCTAssertEqual(try millis(epochDir.appendingPathComponent(e.epochKeyId + ".created")), e.epochCreatedAtUnixMs)
        XCTAssertEqual(try millis(epochDir.appendingPathComponent(e.epochKeyId + ".superseded")), e.epochSupersededAtUnixMs)
    }

    private func millis(_ url: URL) throws -> Int64? {
        Int64(try String(contentsOf: url, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines))
    }
}
