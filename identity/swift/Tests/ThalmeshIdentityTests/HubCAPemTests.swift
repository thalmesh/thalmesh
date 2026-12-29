import CryptoKit
import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshIdentity

/// The hub CA a signed JoinBundle carries (contracts 1.7 step 6): CA certificates only.
final class HubCAPemTests: XCTestCase {
    private func pem(_ text: String) -> Data {
        Data(text.utf8)
    }

    private func refused(_ text: String, file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertThrowsError(try HubCAPem.check(pem(text)), file: file, line: line) {
            XCTAssertTrue($0 is HubCARefused, file: file, line: line)
        }
    }

    func testOneOrMoreCACertificatesPass() throws {
        XCTAssertEqual(try HubCAPem.check(pem(HubCAFixtures.ca)).count, 1)
        let two = "\n" + HubCAFixtures.ca + "\n\n" + HubCAFixtures.ca + "\n"
        XCTAssertEqual(try HubCAPem.check(pem(two)).count, 2)
        let crlf = HubCAFixtures.ca.replacingOccurrences(of: "\n", with: "\r\n")
        XCTAssertEqual(try HubCAPem.check(pem(crlf)).count, 1)
    }

    func testCertificatesThatAreNotCAsAreRefused() {
        refused(HubCAFixtures.leaf)
        refused(HubCAFixtures.noConstraints)
        refused(HubCAFixtures.ca + "\n" + HubCAFixtures.leaf)
        refused(HubCAFixtures.duplicateTrueFalse)
        refused(HubCAFixtures.duplicateFalseTrue)
        refused(HubCAFixtures.version1WithExtensions)
    }

    /// The layout cases Go's `encoding/pem` and the C# check decide this way; the Swift check must agree, or a
    /// bundle one side signs is refused by the other.
    func testTheTextLayoutMatchesGo() throws {
        let lines = HubCAFixtures.ca.components(separatedBy: "\n")
        let first = lines[0]
        let last = lines[lines.count - 1]
        let body = Array(lines.dropFirst().dropLast())
        func joined(_ parts: [String], _ separator: String = "\n") -> String {
            parts.joined(separator: separator) + separator
        }
        let accepted: [String: String] = [
            "crlf": joined(lines, "\r\n"),
            "blank line": joined([first] + body + ["", last]),
            "indented body": joined([first] + body.map { "  " + $0 } + [last]),
            "space in base64": joined([first] + body.map { String($0.prefix(10)) + " " + $0.dropFirst(10) } + [last]),
            "tab in base64": joined([first] + body.map { String($0.prefix(10)) + "\t" + $0.dropFirst(10) } + [last]),
            "trailing whitespace after markers": joined([first + " \t"] + body + [last + "  "]),
        ]
        for (name, text) in accepted {
            XCTAssertEqual(try? HubCAPem.check(pem(text)).count, 1, name)
        }
        let refusedCases: [String: String] = [
            "byte order mark": "\u{FEFF}" + HubCAFixtures.ca,
            "CR only": joined(lines, "\r"),
            "indented BEGIN": "  " + HubCAFixtures.ca,
            "indented END": joined([first] + body + ["  " + last]),
            "no-break space in base64": joined([first] + body.map { $0 + "\u{00A0}" } + [last]),
            "U+2028 line breaks": joined(lines, "\u{2028}"),
            "vertical tab line breaks": joined(lines, "\u{0B}"),
            "text after BEGIN": joined([first + "x"] + body + [last]),
        ]
        for (name, text) in refusedCases {
            XCTAssertThrowsError(try HubCAPem.check(pem(text)), name)
        }
    }

    func testThePemWrittenOutIsPlain() throws {
        let messy = HubCAFixtures.ca.replacingOccurrences(of: "\n", with: "\r\n") + "\n\n"
        let clean = HubCAPem.pem(try HubCAPem.check(pem(messy)))
        let text = String(decoding: clean, as: UTF8.self)
        XCTAssertEqual(text, HubCAFixtures.ca + "\n")
        XCTAssertFalse(text.contains("\r"))
    }

    func testAnythingButCertificateBlocksIsRefused() {
        refused("")
        refused("   \n")
        refused("hello\n" + HubCAFixtures.ca)
        refused(HubCAFixtures.ca + "\ntrailing")
        refused(HubCAFixtures.ca.replacingOccurrences(of: "CERTIFICATE", with: "PRIVATE KEY"))
        refused(HubCAFixtures.ca.replacingOccurrences(of: "-----END CERTIFICATE-----", with: ""))
        let header = HubCAFixtures.ca.replacingOccurrences(
            of: "-----BEGIN CERTIFICATE-----", with: "-----BEGIN CERTIFICATE-----\nProc-Type: 4,ENCRYPTED")
        refused(header)
        refused("-----BEGIN CERTIFICATE-----\nnot base64!\n-----END CERTIFICATE-----\n")
        refused("-----BEGIN CERTIFICATE-----\naGVsbG8=\n-----END CERTIFICATE-----\n")
    }

    func testCompleteKeepsACheckedCAAndRefusesAnythingElse() throws {
        let crlf = HubCAFixtures.ca.replacingOccurrences(of: "\n", with: "\r\n")
        let good = try pair(hubCA: nil, rawCA: pem(crlf))
        XCTAssertEqual(good.hubCAPem, pem(HubCAFixtures.ca + "\n"), "the checked certificates, as plain PEM")
        XCTAssertNil(try pair(hubCA: nil, rawCA: nil).hubCAPem)
        XCTAssertThrowsError(try pair(hubCA: nil, rawCA: pem(HubCAFixtures.leaf))) {
            XCTAssertTrue($0 is BundleRefused)
        }
    }

    func testTheApproverRefusesToSignABadCA() throws {
        XCTAssertThrowsError(try pair(hubCA: pem(HubCAFixtures.leaf), rawCA: nil)) {
            XCTAssertTrue($0 is HubCARefused)
        }
        XCTAssertEqual(try pair(hubCA: pem(HubCAFixtures.ca), rawCA: nil).hubCAPem, pem(HubCAFixtures.ca + "\n"))
        XCTAssertNil(try pair(hubCA: Data(), rawCA: nil).hubCAPem, "empty counts as no CA")
    }

    /// Pairs a device. `hubCA` goes through the approver's checked builder; `rawCA` is set on the bundle
    /// directly and re-signed, as a careless or hostile approver could.
    private func pair(hubCA: Data?, rawCA: Data?) throws -> Joined {
        let scope = try TestScope()
        var join = try Join.new(request: try request())
        let approval = try Approval.begin(
            commitment: join.commitment, root: scope.root.publicKey.keyID, admin: scope.admin.publicKey.keyID)
        let (r, _) = try join.reveal(challenge: approval.challenge)
        let (q, _) = try approval.finish(reveal: r)
        let node = try ApproverRecords.nodeRecord(admin: scope.admin, request: q, grant: Grant(enrolledAtUnixMs: 1))
        var signed = try ApproverRecords.bundle(
            admin: scope.admin, root: scope.root.publicKey, node: node, records: scope.records, caHint: "",
            hubCAPem: hubCA)
        if let rawCA {
            var b = try TMJoinBundle(serializedBytes: signed.bundle)
            b.hubCaPem = rawCA
            signed.bundle = try b.serializedData()
            signed.signature.value = try scope.admin.signNormalized(context: Join.bundleContext, message: signed.bundle)
        }
        return try join.complete(signed, now: 2)
    }

    private func request() throws -> TMJoinRequest {
        let id = P256.Signing.PrivateKey()
        let key = try IdentityPublicKey(sec1: id.publicKey.x963Representation)
        return TMJoinRequest.with {
            $0.scope = "scope-a"
            $0.nodeID = "app-ca"
            $0.kind = .app
            $0.identityPublicKey = key.sec1
            $0.natsUser = "U" + String(repeating: "C", count: 55)
            $0.mailbox = "cacacacacacacacacaca"
        }
    }
}
