import Foundation

/// One hub as the scope file lists it.
public struct ScopeFileHub: Codable, Equatable, Sendable {
    /// The hub's node id.
    public var nodeID: String
    /// URLs for hub-to-hub leaf links; apps do not use them.
    public var hubLeafURLs: [String]?
    /// The WebSocket URLs apps connect to.
    public var appWebsocketURLs: [String]?

    public init(nodeID: String, hubLeafURLs: [String]? = nil, appWebsocketURLs: [String]? = nil) {
        self.nodeID = nodeID
        self.hubLeafURLs = hubLeafURLs
        self.appWebsocketURLs = appWebsocketURLs
    }

    enum CodingKeys: String, CodingKey {
        case nodeID = "node_id"
        case hubLeafURLs = "hub_leaf_urls"
        case appWebsocketURLs = "app_websocket_urls"
    }
}
