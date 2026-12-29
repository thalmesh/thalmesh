import Foundation

/// A scope's trust anchor, pinned in every node's and app's config.
public struct RootKey: Sendable {
    public let scope: String
    public let publicKey: IdentityPublicKey

    public init(scope: String, publicKey: IdentityPublicKey) {
        self.scope = scope
        self.publicKey = publicKey
    }
}
