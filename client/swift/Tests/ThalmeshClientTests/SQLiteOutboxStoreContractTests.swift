import XCTest

@testable import ThalmeshClient

/// The SQLite store keeps the same contract of `OutboxStore` as the in-memory one.
final class SQLiteOutboxStoreContractTests: OutboxStoreContractTests {
    override func makeStore() async throws -> any OutboxStore {
        try SQLiteOutboxStore(url: makeTempDirectory().appendingPathComponent("outbox.sqlite"))
    }
}
