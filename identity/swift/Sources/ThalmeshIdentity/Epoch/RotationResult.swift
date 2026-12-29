import Foundation

/// What one rotation call did.
public struct RotationResult {
    /// The newest key, now published.
    public let current: EpochKey
    /// The ids of the keys deleted.
    public let deleted: [KeyID]
    /// Key files that could not be read; left alone.
    public let unreadable: [any Error]
}
