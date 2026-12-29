import XCTest

@testable import ThalmeshClient

/// The SQLite store keeps the same contract of `InboxStore` as the in-memory one.
final class SQLiteInboxStoreContractTests: InboxStoreContractTests {
    override func makeStore() async throws -> any InspectableInboxStore {
        try SQLiteInboxStore(url: makeTempDirectory().appendingPathComponent("inbox.sqlite"))
    }
}
