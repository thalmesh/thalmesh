import Foundation
import XCTest

@testable import ThalmeshClient

/// A hub that serves WebSocket over TLS: trusted with its CA, refused without it.
final class TlsHubTests: TransportTestCase {
    private func tlsHub(_ certificates: TestCertificates.Server, user: HubUser) async throws -> LoopbackHub {
        let hub = try LoopbackHub(users: [user], tls: certificates)
        addTeardownBlock { hub.stop() }
        try await hub.start()
        return hub
    }

    func testConnectsWhenTheScopesCAIsGiven() async throws {
        let certificates = try TestCertificates.make(for: self)
        let user = try HubUser.make()
        let hub = try await tlsHub(certificates, user: user)
        var settings = config(hubs: [hub.url], user: user)
        settings.rootCertificate = certificates.caFile
        let transport = try transport(settings)

        try await transport.connect()
        let current = await transport.connectedHub
        XCTAssertEqual(current, hub.url)
        _ = try await transport.publish(subject: ownSubject, payload: Data([1]), msgID: "tls")
    }

    func testRefusesTheHubWithoutTheCA() async throws {
        let certificates = try TestCertificates.make(for: self)
        let user = try HubUser.make()
        let hub = try await tlsHub(certificates, user: user)

        try await assertRefused(config(hubs: [hub.url], user: user))
    }

    func testRefusesTheHubWithAnotherCA() async throws {
        let certificates = try TestCertificates.make(for: self)
        let other = try TestCertificates.make(for: self)
        let user = try HubUser.make()
        let hub = try await tlsHub(certificates, user: user)
        var settings = config(hubs: [hub.url], user: user)
        settings.rootCertificate = other.caFile

        try await assertRefused(settings)
    }

    private func assertRefused(_ settings: ScopeConfig) async throws {
        let transport = try transport(settings)
        do {
            try await transport.connect()
            XCTFail("connected to a hub whose certificate is not trusted")
        } catch ThalmeshClientError.noHubReachable(_, let cause) {
            let text = (cause ?? "").lowercased()
            XCTAssertTrue(
                text.contains("tls") || text.contains("certificate") || text.contains("ssl"),
                "the cause does not name TLS or the certificate: \(text)")
        }
        let current = await transport.connectedHub
        XCTAssertNil(current)
    }
}
