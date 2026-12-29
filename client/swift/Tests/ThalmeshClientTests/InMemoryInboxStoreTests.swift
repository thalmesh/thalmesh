import XCTest

@testable import ThalmeshClient

/// The in-memory store keeps the contract of `InboxStore`.
final class InMemoryInboxStoreTests: InboxStoreContractTests {
    override func makeStore() async throws -> any InspectableInboxStore {
        InMemoryInboxStore()
    }
}
