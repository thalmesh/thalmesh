import Foundation

/// The bounds that keep one hostile or broken sender from using up the receiver.
public enum ReceiverLimits {
    /// The highest seq accepted on an ordered lane (2 to the power 53, what every client can count exactly).
    public static let maxSeq: UInt64 = 1 << 53
    /// Lanes one sender may have in memory at once, pinned ones included.
    public static let maxLanesPerSender = 64
    /// Envelopes one lane holds while it waits for a missing seq.
    public static let maxWaitingPerLane = 1024
    /// Waiting Bodies per sender, in bytes.
    public static let maxWaitingBytesPerSender = 16 * 1024 * 1024
    /// Waiting Bodies per sender.
    public static let maxWaitingPerSender = 2048
    /// Entries read from the store per page while restoring.
    public static let restorePageSize = 64
    /// The least time between two prunes of the store.
    public static let pruneIntervalMs: Int64 = 60 * 60 * 1000
}
