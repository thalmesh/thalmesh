import Foundation
import ThalmeshMessaging

/// A valid, unrevoked NodeRecord with its parsed key.
public struct NodeView: Sendable {
    public let record: TMNodeRecord
    public let keyID: KeyID
    public let publicKey: IdentityPublicKey
}
