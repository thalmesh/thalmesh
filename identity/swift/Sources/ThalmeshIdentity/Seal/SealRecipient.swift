import CryptoKit
import Foundation
import ThalmeshMessaging

/// One epoch public key to wrap the content key to.
public struct SealRecipient: Sendable {
    public let epochKeyID: KeyID
    /// SEC1 uncompressed point.
    public let publicKey: Data

    public init(epochKeyID: KeyID, publicKey: Data) {
        self.epochKeyID = epochKeyID
        self.publicKey = publicKey
    }
}
