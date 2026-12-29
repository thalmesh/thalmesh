import Foundation

extension EpochRotation {
    /// `rotate` for a publisher that has to wait, such as a put over the network. The steps and their order are
    /// the same: older keys are marked superseded only after the publish succeeded. The store is read before the
    /// publish and written after it, so callers run one rotate per store at a time (two overlapping calls could
    /// each generate a key).
    public static func rotate(
        store: any EpochKeyStore,
        signer: any IdentitySigner,
        scope: String,
        nodeID: String,
        publisher: any AsyncEpochKeyPublisher,
        now: Int64,
        intervalMs: Int64
    ) async throws -> RotationResult {
        let (keys, unreadable, current) = try prepare(store: store, now: now, intervalMs: intervalMs)
        try await publisher.publish(record(signer: signer, scope: scope, nodeID: nodeID, key: current))
        return try finish(store: store, keys: keys, unreadable: unreadable, current: current, now: now)
    }
}
