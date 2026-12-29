import Foundation
import ThalmeshMessaging

/// A record `Roster.load` did not use, with the rule it broke.
public struct RejectedRecord: Sendable {
    /// Position in `load`'s input.
    public let index: Int
    public let type: TMRecordType
    /// The rule name: R1, S1-S4, A1-A3, V1-V2, N1-N4, E1-E3.
    public let rule: String
    public let reason: String
}
