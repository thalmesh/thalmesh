import Foundation
import ThalmeshMessaging

@testable import ThalmeshClient

/// A store the contract tests can look into: whether a key is known (settled or not) and the skipped ranges.
protocol InspectableInboxStore: InboxStore {
    func contains(_ key: String) async throws -> Bool
    func skipped(_ lane: LaneKey) async throws -> [TMSeqRange]
}

extension InMemoryInboxStore: InspectableInboxStore {}
extension SQLiteInboxStore: InspectableInboxStore {}
