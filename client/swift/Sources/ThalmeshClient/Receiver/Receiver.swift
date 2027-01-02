import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// The receiving half of a device: verifies sealed envelopes, files them durably, keeps ordered lanes in order
/// and hands the messages to the app (receiver rules 1 to 10 of the envelope contract).
///
/// Open and verify come from `ThalmeshIdentity`; this type adds the destination check, expiry, dedup, lanes
/// and quotas. Every method takes the clock as `now` (unix ms). Callers feed it what the transport pulls,
/// then ack the hub message unless the result `isRetryable` (see `DropReason.isRetryable`), and call `tick` now and then (about every second while the
/// app runs) so gaps are given up and the inbox is pruned.
public actor Receiver {
    let scope: String
    let mailbox: String
    let roles: Set<String>
    let keys: any EpochKeyProvider
    let store: any InboxStore
    let sink: any DeliverySink
    let ackSink: any AckSink
    let quota: ReceiverQuota

    var roster: Roster
    var lanes: [LaneKey: Lane] = [:]
    /// Lanes a receive is working on across a suspension; they count against the lane cap.
    var pins: [LaneKey: Int] = [:]
    /// Floors advanced in memory, so a lane evicted mid-receive comes back where it was.
    var floorMemos: [LaneKey: FloorMemo] = [:]
    var held: [String: HeldTotal] = [:]
    var inflight: Set<String> = []
    var outgoing: [HandOverStep] = []
    var draining = false
    var restored = false
    var restoreTask: Task<Void, Never>?
    var restoreCursor: InboxCursor?
    var lastPrune: Int64?
    var lastLinked: Int64?
    var firstLink = true
    var counters: [String: Int] = [:]

    /// Creates a receiver for the scope of `roster`, which must already be verified (`Roster.load`).
    /// - Parameters:
    ///   - mailbox: this node's mailbox token.
    ///   - roles: the roles this node holds, for envelopes addressed to a role.
    ///   - keys: this node's epoch keys.
    public init(
        mailbox: String,
        roles: Set<String> = [],
        roster: Roster,
        keys: any EpochKeyProvider,
        store: any InboxStore,
        sink: any DeliverySink,
        ackSink: any AckSink,
        quota: ReceiverQuota = .standard
    ) {
        self.scope = roster.scope
        self.mailbox = mailbox
        self.roles = roles
        self.roster = roster
        self.keys = keys
        self.store = store
        self.sink = sink
        self.ackSink = ackSink
        self.quota = quota
    }

    /// Swaps in a newer verified roster of the same scope (another scope is ignored). Envelopes that wait are
    /// checked against it when they are released, so a node revoked meanwhile is not delivered.
    public func setRoster(_ newRoster: Roster) {
        if newRoster.scope == scope {
            roster = newRoster
        }
    }

    /// How often things happened: `dropped.<reason>`, the result names, `store.failed`, `lanes.full`,
    /// `quota.full`, `restore.failed`, `load.failed`, `load.missing`, `released.expired`, `released.revoked`,
    /// `deliver.failed`.
    public var counts: [String: Int] {
        counters
    }

    /// How many ordered lanes are in memory.
    public var laneCount: Int {
        lanes.count
    }

    /// Whether the inbox has been restored from the store.
    public var isRestored: Bool {
        restored
    }

    func count(_ name: String) {
        counters[name, default: 0] += 1
    }
}
