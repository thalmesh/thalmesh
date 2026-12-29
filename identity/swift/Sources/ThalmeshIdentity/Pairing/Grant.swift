import Foundation

/// What the approver adds when it signs a node record: roles and hub URLs
/// come from the approver's input, never from defaults.
public struct Grant: Sendable {
    public var rolesAllowed: [String] = []
    public var hubLeafURLs: [String] = []
    public var appWebSocketURLs: [String] = []
    /// Hubs only: the hub service's peer NATS user (contracts 3.3).
    public var peerNatsUser: String = ""
    public var enrolledAtUnixMs: Int64 = 0

    public init(
        rolesAllowed: [String] = [],
        hubLeafURLs: [String] = [],
        appWebSocketURLs: [String] = [],
        peerNatsUser: String = "",
        enrolledAtUnixMs: Int64 = 0
    ) {
        self.rolesAllowed = rolesAllowed
        self.hubLeafURLs = hubLeafURLs
        self.appWebSocketURLs = appWebSocketURLs
        self.peerNatsUser = peerNatsUser
        self.enrolledAtUnixMs = enrolledAtUnixMs
    }
}
