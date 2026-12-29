import Foundation

/// A lane floor the receiver advanced in memory, kept for as long as the lane may be rebuilt from it.
struct FloorMemo {
    var value: UInt64
    /// The store has this value (or a higher one).
    var written: Bool
    /// Writing it to the store failed. It is kept only while the lane is in memory or pinned; after that the
    /// lane comes back at the floor the store has.
    var failed = false
}
