import Foundation
import XCTest

@testable import ThalmeshIdentity

private struct HubCAFile: Decodable {
    struct Case: Decodable {
        let name: String
        let der: String
        let accept: Bool
    }
    let cases: [Case]
}

/// The certificates every language must decide alike as a hub CA.
final class HubCAVectorTests: XCTestCase {
    func testEveryCertificateIsDecidedAsTheOtherLanguagesDecideIt() throws {
        let file = try VectorFiles.load("hubca/hubca.json", as: HubCAFile.self)
        XCTAssertFalse(file.cases.isEmpty)
        for c in file.cases {
            let pem = HubCAPem.pem([hex(c.der)])
            if c.accept {
                XCTAssertNoThrow(try HubCAPem.check(pem), c.name)
            } else {
                XCTAssertThrowsError(try HubCAPem.check(pem), c.name) {
                    XCTAssertTrue($0 is HubCARefused, c.name)
                }
            }
        }
    }

    /// Security refuses some of the cases before our own check sees them, which could hide a gap in it.
    func testOurOwnCheckDecidesEveryCaseWithoutSecurity() throws {
        for c in try VectorFiles.load("hubca/hubca.json", as: HubCAFile.self).cases {
            XCTAssertEqual(CertificateConstraints.isCA(hex(c.der)), c.accept, c.name)
        }
    }
}
