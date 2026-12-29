import Foundation
import ThalmeshMessaging

/// A verified message handed to the app.
public struct Delivery: Sendable {
    /// The scope the message arrived in.
    public let scope: String
    /// The Body the sender signed, already opened and checked.
    public let body: TMBody
    /// The node whose identity key signed the Body (always `body.node`).
    public let signerNode: String

    /// Creates a delivery.
    public init(scope: String, body: TMBody, signerNode: String) {
        self.scope = scope
        self.body = body
        self.signerNode = signerNode
    }
}
