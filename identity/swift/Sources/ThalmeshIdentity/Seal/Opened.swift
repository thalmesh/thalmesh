import CryptoKit
import Foundation
import ThalmeshMessaging

/// A verified envelope.
public struct Opened: Sendable {
    public let body: TMBody
    public let bodyBytes: Data
    public let signerNode: String
}
