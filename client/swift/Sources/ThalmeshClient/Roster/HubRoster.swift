import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// The scope's roster on a hub, through the hub service API (contracts 1.5 and 3.3): request/reply on
/// `{scope}.hub.roster.get` and `.put` over a `MailboxTransport`.
///
/// The hub is never trusted: `pull()` hands every record it got to `Roster.load` against the pinned root, and
/// `PutResult.ok` only decides whether `put` throws. One pull is one hub's view: a reader that needs completeness
/// (revocations) pulls every reachable hub, joins the `records` of each pull (and its own stored ones) and calls
/// `evaluate`. `{scope}.hub.roster.watch` is not served here; a caller that wants news pulls again.
public struct HubRoster: Sendable {
    /// Chunks one pull accepts before it gives up (contracts 3.3).
    public static let maxChunks = 2048
    /// The largest single chunk accepted, in bytes (hubs cut at 256 KiB).
    public static let maxChunkBytes = 1024 * 1024
    /// The most one pull keeps in memory, in bytes: the size limit of a reader's own roster copy (contracts 3.3).
    public static let maxPullBytes = 256 * 1024 * 1024
    /// The overall time limit of one pull, in seconds: 10 minutes.
    public static let defaultPullLimit: TimeInterval = 600

    private let transport: any MailboxTransport
    private let root: RootKey
    private let pullLimit: TimeInterval
    private let requestTimeout: TimeInterval

    /// Creates the roster access for `root.scope` over `transport`. `requestTimeout` bounds each single request;
    /// `pullLimit` bounds a whole pull (clamped to 1 ms ... 1 day; an app in the background sets its own, shorter).
    public init(
        transport: any MailboxTransport,
        root: RootKey,
        pullLimit: TimeInterval = HubRoster.defaultPullLimit,
        requestTimeout: TimeInterval = 10
    ) {
        self.transport = transport
        self.root = root
        self.pullLimit = pullLimit.isNaN ? HubRoster.defaultPullLimit : min(max(pullLimit, 0.001), 86_400)
        self.requestTimeout = requestTimeout
    }

    /// Reads every current record chunk by chunk and verifies them at `now` (unix ms; by default the clock when
    /// the last chunk came in). An empty reply counts as a hub without records.
    ///
    /// Throws `rosterIncomplete` after `maxChunks` chunks, `pullLimit` seconds, a chunk over `maxChunkBytes`, more
    /// than `maxPullBytes` in all or a revision that does not advance; what the transport throws (`notConnected`,
    /// `requestTimedOut`, `noResponders`, `permissionDenied`, `CancellationError`); or a protobuf error for a reply
    /// that does not parse.
    public func pull(now: Int64? = nil) async throws -> RosterPull {
        let (records, revision) = try await collect()
        return evaluate(records, revision: revision, now: now ?? Self.clock())
    }

    /// Verifies `records` (from one or more pulls, or stored ones) against the pinned root at `now` (unix ms).
    public func evaluate(_ records: [TMSignedRecord], revision: UInt64 = 0, now: Int64) -> RosterPull {
        let loaded = Roster.load(root: root, records: records, now: now)
        return RosterPull(records: records, roster: loaded.roster, rejected: loaded.rejected, revision: revision)
    }

    /// Submits `record` to the hub. Throws `rosterPutRefused` carrying the hub's reason when it says no, also for
    /// `superseded` (already stored, or older than what is); `HubRoster`'s epoch key publisher takes that one as
    /// done. The answer is advisory (contracts 3.3); a writer that must know reads the record back with `pull()`.
    public func put(_ record: TMSignedRecord) async throws {
        let reply = try await transport.request(
            subject: try TMSubjects.hubRosterPut(scope: root.scope),
            payload: try record.serializedData(),
            timeout: requestTimeout)
        let result = try TMPutResult(serializedBytes: reply)
        if !result.ok {
            throw ThalmeshClientError.rosterPutRefused(reason: result.reason)
        }
    }

    static func clock() -> Int64 {
        Int64(Date().timeIntervalSince1970 * 1000)
    }

    private func collect() async throws -> ([TMSignedRecord], UInt64) {
        let pager = RosterPager(
            transport: transport,
            subject: try TMSubjects.hubRosterGet(scope: root.scope),
            timeout: requestTimeout)
        let limit = pullLimit
        do {
            return try await withTimeout(seconds: limit) { try await pager.run() }
        } catch is TimeoutError {
            if Task.isCancelled {
                throw CancellationError()
            }
            throw ThalmeshClientError.rosterIncomplete("no final chunk after \(Int(limit)) s")
        }
    }
}
