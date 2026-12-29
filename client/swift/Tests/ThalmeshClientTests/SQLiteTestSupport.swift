import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

extension XCTestCase {
    /// A new empty folder for this test, removed when the test ends.
    func makeTempDirectory() throws -> URL {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("thalmesh-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: directory) }
        return directory
    }
}

/// An entry on lane `chat` of `scope-a` for the SQLite tests.
func sqliteTestEntry(_ key: String, seq: UInt64, node: String = "node-a", filedAt: Int64 = 0) -> InboxEntry {
    InboxEntry(
        key: key, lane: LaneKey(scope: "scope-a", node: node, lane: "chat"), seq: seq, filedAt: filedAt,
        body: Data([1, 2, 3]), signer: Data(count: 16))
}
