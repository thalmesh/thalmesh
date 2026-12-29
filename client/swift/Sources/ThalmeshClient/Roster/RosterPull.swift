import ThalmeshIdentity
import ThalmeshMessaging

/// What a roster pull from one hub gave: the records as received, the verified roster and what verification left
/// out. It is one hub's view: join the `records` of several pulls and call `HubRoster.evaluate` for the union.
public struct RosterPull: Sendable {
    /// Every record the hub sent, in order; `rejected[i].index` points into this list.
    public let records: [TMSignedRecord]
    /// The roster built from the records that passed `Roster.load`.
    public let roster: Roster
    /// The records the library rejected, with the rule each broke. Hub input is never trusted, only listed here.
    public let rejected: [RejectedRecord]
    /// The revision of the last chunk: that hub's own counter, only for logs (a pull always starts at 0).
    public let revision: UInt64
}
