import Foundation
import ThalmeshMessaging

/// The receiver's durable state: filed envelopes (the dedup window and the waiting Bodies) and lane floors.
///
/// ## Atomicity and crashes
/// Every call must be atomic, and `file` must be durable when it returns: the receiver acks only after that.
/// A kill between two calls must never lose a filed envelope.
///
/// When the receiver hands messages over it calls, in this order: `setLaneFloor` for the lane, then `entry`
/// and the app's delivery for each released seq, then `settle`. A crash after the floor step but before
/// `settle` leaves the entry unsettled below the floor; the next restore finds it with `unsettled` and hands
/// it over again. Delivery is therefore at least once, never lost. The reverse order (settle first) could
/// lose a message, which is why a store must not reorder or batch these calls.
///
/// ## Ordering
/// `scope`, `node` and `lane` are ASCII tokens and `key` is lowercase hex, so every order below is the
/// byte-wise (UTF-8) order of the strings. A durable store must page with that order (for example a BINARY
/// collation), or `unsettled` would return different pages than the in-memory store.
///
/// ## The prune window
/// `prune` forgets what is older than a cutoff, and the receiver chooses that cutoff. The window it
/// prunes behind (`TMReceiverRules.seenWindowMs`, 9 days) must stay longer than the longest envelope
/// lifetime (`TMReceiverRules.defaultLifetimeMs`, 7 days) plus the clock skew (`TMReceiverRules.skewMs`).
/// Otherwise an old envelope could be replayed after its marker or lane floor is gone and still look
/// fresh. A store does not enforce this; it prunes exactly where it is told to.
public protocol InboxStore: Sendable {
    /// Files `entry` unless its key is already known (settled or not). Returns true when it was new.
    func file(_ entry: InboxEntry) async throws -> Bool

    /// Forgets a filed key, Body and marker alike (the receiver refused the envelope after filing it).
    /// Works on a settled key too; an unknown key is a no-op.
    func unfile(_ key: String) async throws

    /// Drops the Body of `key` and keeps its marker, so a later copy still reads as a duplicate. `at` is the
    /// time of settling (unix ms); `prune` ages the marker from it, not from the time of filing.
    /// An unknown key is a no-op, and settling twice keeps the first time.
    func settle(_ key: String, at: Int64) async throws

    /// The entry of `key`; nil when it was never filed, was unfiled, or is settled.
    func entry(_ key: String) async throws -> InboxEntry?

    /// Up to `limit` entries of `scope` that still hold a Body and sort after `cursor`, ordered by node, lane,
    /// seq, key. A `limit` of 0 or less returns nothing.
    func unsettled(scope: String, after cursor: InboxCursor?, limit: Int) async throws -> [InboxEntry]

    /// The highest seq of `lane` that was delivered or skipped; 0 when none.
    func laneFloor(_ lane: LaneKey) async throws -> UInt64

    /// Raises the floor of `lane` to `floor` (never lowers it) and records the skipped ranges. `at` (unix ms)
    /// stamps the lane's floor and ranges for `prune`; a stamp only moves forward.
    ///
    /// Overlapping and touching ranges are merged and invalid ones (`from` above `to`) are ignored. Ranges
    /// belong to seqs the lane gave up or used up, so they normally lie at or below the floor; a store keeps
    /// them as given and does not clip them to it.
    func setLaneFloor(_ lane: LaneKey, floor: UInt64, skipped: [TMSeqRange], at: Int64) async throws

    /// Forgets settled markers settled before `cutoff`, and floors and skipped ranges stamped before it.
    /// A marker or stamp exactly at `cutoff` stays. Entries that still hold a Body stay, and so do the floor
    /// and ranges of a lane that still has one: dropping them would let a stored envelope be filed twice.
    func prune(before cutoff: Int64) async throws
}
