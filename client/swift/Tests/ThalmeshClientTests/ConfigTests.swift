import Foundation
import XCTest

@testable import ThalmeshClient

final class ConfigTests: XCTestCase {
    private func hubs(_ urls: String...) -> HubList {
        HubList(urls: urls.map { URL(string: $0)! })
    }

    private func config(
        scope: String = "scope-a",
        mailbox: String = testMailbox,
        hubs: HubList
    ) -> ScopeConfig {
        ScopeConfig(scope: scope, mailbox: mailbox, hubs: hubs, credential: .nkeySeed("SUASEED"))
    }

    func testDefaults() {
        let config = config(hubs: hubs("ws://a"))
        XCTAssertEqual(config.consumerName, "mb-\(testMailbox)")
        XCTAssertFalse(config.createConsumerIfMissing)
        XCTAssertNil(config.rootCertificate)
        XCTAssertEqual(config.fetchBatch, 64)
        XCTAssertEqual(config.fetchExpires, 5)
        XCTAssertEqual(config.pingInterval, 5)
        XCTAssertEqual(config.connectTimeout, 5)
    }

    func testValidConfigPasses() throws {
        let config = config(hubs: hubs("ws://a", "wss://b"))
        try config.validate()
        XCTAssertEqual(try config.mailboxSubject(), "scope-a.node.\(testMailbox).in")
    }

    func testReservedOrMalformedTokensAreRejected() {
        XCTAssertThrowsError(try config(scope: "local", hubs: hubs("ws://a")).validate())
        XCTAssertThrowsError(try config(scope: "Scope", hubs: hubs("ws://a")).validate())
        XCTAssertThrowsError(try config(mailbox: "short", hubs: hubs("ws://a")).validate())
    }

    func testValidationOrder() {
        // Tokens come before hubs.
        XCTAssertThrowsError(try config(scope: "local", hubs: hubs("nats://a")).validate()) { error in
            XCTAssertNotEqual(error as? ThalmeshClientError, .invalidConfig("hub nats://a is not ws:// or wss://"))
        }
        // Hub schemes come before the fetch limits.
        var bad = config(hubs: hubs("nats://a"))
        bad.fetchBatch = 0
        XCTAssertThrowsError(try bad.validate()) { error in
            XCTAssertEqual(error as? ThalmeshClientError, .invalidConfig("hub nats://a is not ws:// or wss://"))
        }
    }

    func testHubsMustBeWebSocketAndPresent() {
        XCTAssertThrowsError(try config(hubs: hubs("nats://a")).validate())
        XCTAssertThrowsError(try config(hubs: hubs("http://a")).validate())
        XCTAssertThrowsError(try config(hubs: HubList(urls: [])).validate()) { error in
            XCTAssertEqual(error as? ThalmeshClientError, .invalidConfig("scope scope-a has no hubs"))
        }
    }

    func testFetchLimitsMustBePositive() {
        var config = config(hubs: hubs("ws://a"))
        config.fetchBatch = 0
        XCTAssertThrowsError(try config.validate())
        config.fetchBatch = 1
        config.fetchExpires = 0
        XCTAssertThrowsError(try config.validate())
    }

    func testTimeLimitsMustBeFiniteAndPositive() {
        var config = config(hubs: hubs("ws://a"))
        for bad in [TimeInterval.nan, .infinity, -1, 0] {
            config.fetchExpires = bad
            XCTAssertThrowsError(try config.validate(), "fetchExpires \(bad)")
            config.fetchExpires = 1
            config.connectTimeout = bad
            XCTAssertThrowsError(try config.validate(), "connectTimeout \(bad)")
            config.connectTimeout = 1
        }
        XCTAssertNoThrow(try config.validate())
    }

    func testCredentialDescriptionHidesTheSeed() {
        let seed = NatsCredential.nkeySeed("SUAVERYSECRETSEED")
        XCTAssertFalse("\(seed)".contains("SECRET"))
        XCTAssertFalse(String(describing: config(hubs: hubs("ws://a")).credential).contains("SUASEED"))
        let file = NatsCredential.nkeySeedFile(URL(fileURLWithPath: "/keys/device.nk"))
        XCTAssertTrue("\(file)".contains("/keys/device.nk"))
    }

    func testTransportRefusesAnInvalidConfig() {
        XCTAssertThrowsError(try NatsMailboxTransport(config: config(hubs: hubs("nats://a"))))
    }

    func testNoHubReachableCarriesTheLastError() async throws {
        let port = try LoopbackHub.freePort()
        var settings = config(hubs: hubs("ws://127.0.0.1:\(port)"))
        settings.connectTimeout = 2
        let transport = try NatsMailboxTransport(config: settings)
        do {
            try await transport.connect()
            XCTFail("connected to nothing")
        } catch let error as ThalmeshClientError {
            guard case .noHubReachable(let scope, let cause) = error else {
                return XCTFail("unexpected \(error)")
            }
            XCTAssertEqual(scope, "scope-a")
            XCTAssertFalse(cause?.isEmpty ?? true)
            XCTAssertTrue((error.errorDescription ?? "").contains(cause ?? "?"))
        }
    }
}
