import Foundation
import ThalmeshMessaging

/// What a completed pairing gives the device to write into its scope config.
public struct Joined: Sendable {
    public let root: RootKey
    public let node: NodeView
    /// The scope's valid hubs in preference order, from signed records only;
    /// their hub_leaf_urls and app_websocket_urls are what to dial.
    public let hubs: [NodeView]
    /// The hub CA the signed bundle carried, checked by `HubCAPem` and written out again as plain PEM (the
    /// certificates that passed, nothing else of the bundle's text); nil when the bundle had none, which leaves the
    /// CA to the device's own config. Pin it as the only trust anchor for the hubs.
    public let hubCAPem: Data?

    public init(root: RootKey, node: NodeView, hubs: [NodeView], hubCAPem: Data? = nil) {
        self.root = root
        self.node = node
        self.hubs = hubs
        self.hubCAPem = hubCAPem
    }
}
