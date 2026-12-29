import XCTest

@testable import ThalmeshIdentity

private struct DeletionFile: Decodable {
    struct Key: Decodable {
        let epochKeyId: String
        let createdAtUnixMs: Int64
        let supersededAtUnixMs: Int64
    }
    struct Case: Decodable {
        let name: String
        let keys: [Key]
        let nowUnixMs: Int64
        let deletable: [String]
    }
    let cases: [Case]
}

final class EpochDeletionVectorTests: XCTestCase {
    func testDeletionCases() throws {
        let file = try VectorFiles.load("epoch/deletion.json", as: DeletionFile.self)
        XCTAssertFalse(file.cases.isEmpty)
        for c in file.cases {
            let keys = try c.keys.map { k -> (id: KeyID, createdAtUnixMs: Int64, supersededAtUnixMs: Int64) in
                (try XCTUnwrap(KeyID(bytes: hex(k.epochKeyId))), k.createdAtUnixMs, k.supersededAtUnixMs)
            }
            let got = EpochRotation.deletable(keys, now: c.nowUnixMs).map(\.description)
            XCTAssertEqual(got, c.deletable.sorted(), c.name)
        }
    }
}
