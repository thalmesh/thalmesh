/// The scheduler claim the roster holds for one host (SPEC 2.1, C1-C4).
public struct HostClaim: Sendable, Equatable {
    public let hostNode: String
    /// The one role the host follows; empty: none, by the claim or by a conflict.
    public let schedulerRole: String
    public let epoch: UInt64
    /// Valid claims at this epoch, the highest, name different roles. The
    /// host follows none until a higher epoch.
    public let conflict: Bool
}
