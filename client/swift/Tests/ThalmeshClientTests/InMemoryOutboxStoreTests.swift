import XCTest

@testable import ThalmeshClient

/// The in-memory store keeps the contract of `OutboxStore`.
final class InMemoryOutboxStoreTests: OutboxStoreContractTests {
    override func makeStore() async throws -> any OutboxStore {
        InMemoryOutboxStore()
    }
}
