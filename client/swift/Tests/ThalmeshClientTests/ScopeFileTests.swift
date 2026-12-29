import Foundation
import XCTest

@testable import ThalmeshClient

final class ScopeFileTests: XCTestCase {
    private var folder: URL!
    private let credential = NatsCredential.nkeySeed("SUASEED")

    override func setUpWithError() throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("thalmesh-scopes-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    override func tearDown() {
        try? FileManager.default.removeItem(at: folder)
    }

    private func write(_ name: String, _ text: String) throws -> URL {
        let url = folder.appendingPathComponent(name)
        try text.write(to: url, atomically: true, encoding: .utf8)
        return url
    }

    private func scopeJSON(hubs: String = ScopeFileTests.hubsJSON, extra: String = "") -> String {
        """
        {"scope": "scope-a", "root_public_key": "04ab", "node_id": "node-a", "kind": "app",
         "mailbox": "\(testMailbox)", "nats_user": "UABC", "hubs": \(hubs)\(extra)}
        """
    }

    private static let hubsJSON = """
        [{"node_id": "hub-1", "hub_leaf_urls": ["nats://h1:7422"],
          "app_websocket_urls": ["wss://h1.example/ws", "wss://h1b.example/ws"]},
         {"node_id": "hub-2", "hub_leaf_urls": null, "app_websocket_urls": ["wss://h2.example/ws"]}]
        """

    func testLoadsScopeMailboxAndHubsInFileOrder() throws {
        let file = try write("scope-a.json", scopeJSON())
        let config = try ScopeConfig.load(scopeFile: file, credential: credential)
        XCTAssertEqual(config.scope, "scope-a")
        XCTAssertEqual(config.mailbox, testMailbox)
        XCTAssertEqual(config.hubs.urls.map(\.absoluteString), [
            "wss://h1.example/ws", "wss://h1b.example/ws", "wss://h2.example/ws",
        ])
        XCTAssertNil(config.rootCertificate)
        XCTAssertEqual(config.consumerName, "mb-\(testMailbox)")
        try config.validate()
    }

    func testRelativeCaFileIsResolvedAgainstTheScopeFilesFolder() throws {
        let file = try write("scope-a.json", scopeJSON(extra: #", "ca_file": "scope-a.ca.pem""#))
        let ca = try write("scope-a.ca.pem", "PEM")
        let config = try ScopeConfig.load(scopeFile: file, credential: credential)
        XCTAssertEqual(config.rootCertificate?.standardizedFileURL.path, ca.standardizedFileURL.path)
    }

    func testAbsoluteCaFileIsKept() throws {
        let elsewhere = folder.appendingPathComponent("other")
        try FileManager.default.createDirectory(at: elsewhere, withIntermediateDirectories: true)
        let ca = elsewhere.appendingPathComponent("hub.pem")
        try "PEM".write(to: ca, atomically: true, encoding: .utf8)
        let file = try write("scope-a.json", scopeJSON(extra: #", "ca_file": "\#(ca.path)""#))
        let config = try ScopeConfig.load(scopeFile: file, credential: credential)
        XCTAssertEqual(config.rootCertificate?.path, ca.path)
    }

    func testMissingCaFileIsAnError() throws {
        let file = try write("scope-a.json", scopeJSON(extra: #", "ca_file": "gone.pem""#))
        XCTAssertThrowsError(try ScopeConfig.load(scopeFile: file, credential: credential)) { error in
            guard case ThalmeshClientError.caFileMissing(let url) = error else {
                return XCTFail("unexpected \(error)")
            }
            XCTAssertEqual(url.lastPathComponent, "gone.pem")
        }
    }

    func testAnExplicitRootCertificateWins() throws {
        let file = try write("scope-a.json", scopeJSON(extra: #", "ca_file": "gone.pem""#))
        let explicit = URL(fileURLWithPath: "/explicit/ca.pem")
        let config = try ScopeConfig.load(scopeFile: file, credential: credential, rootCertificate: explicit)
        XCTAssertEqual(config.rootCertificate, explicit, "an explicit CA is taken as given, ca_file is not looked at")
    }

    func testNullAndMissingListsGiveNoHubs() throws {
        for hubs in ["null", "[]", #"[{"node_id": "hub-1", "hub_leaf_urls": null, "app_websocket_urls": null}]"#] {
            let file = try write("scope-a.json", scopeJSON(hubs: hubs))
            let config = try ScopeConfig.load(scopeFile: file, credential: credential)
            XCTAssertTrue(config.hubs.isEmpty, hubs)
            XCTAssertThrowsError(try config.validate())
        }
        let noHubsKey = try write("none.json", """
            {"scope": "scope-a", "root_public_key": "04ab", "node_id": "n", "kind": "app",
             "mailbox": "\(testMailbox)", "nats_user": "U"}
            """)
        XCTAssertTrue(try ScopeConfig.load(scopeFile: noHubsKey, credential: credential).hubs.isEmpty)
    }

    func testMalformedJSONIsAnError() throws {
        for text in ["{not json", "[]", #"{"scope": 5}"#, ""] {
            let file = try write("bad.json", text)
            XCTAssertThrowsError(try ScopeConfig.load(scopeFile: file, credential: credential), text) { error in
                guard case ThalmeshClientError.invalidScopeFile = error else {
                    return XCTFail("unexpected \(error)")
                }
            }
        }
    }

    func testAMissingFileIsAnError() {
        let file = folder.appendingPathComponent("nope.json")
        XCTAssertThrowsError(try ScopeConfig.load(scopeFile: file, credential: credential)) { error in
            guard case ThalmeshClientError.invalidScopeFile = error else {
                return XCTFail("unexpected \(error)")
            }
        }
    }

    func testTheWholeFileDecodes() throws {
        let file = try write("scope-a.json", scopeJSON(extra: #", "ca_file": "c.pem""#))
        let decoded = try ScopeFile.read(from: file)
        XCTAssertEqual(decoded.rootPublicKey, "04ab")
        XCTAssertEqual(decoded.nodeID, "node-a")
        XCTAssertEqual(decoded.kind, "app")
        XCTAssertEqual(decoded.natsUser, "UABC")
        XCTAssertEqual(decoded.hubs?.count, 2)
        XCTAssertNil(decoded.hubs?[1].hubLeafURLs)
        XCTAssertEqual(decoded.caFile, "c.pem")
    }
}
