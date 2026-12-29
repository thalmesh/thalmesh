import Foundation
import ThalmeshMessaging

/// `EpochKeyPublisher` for a publisher that has to wait, such as one that sends the record over the network.
public protocol AsyncEpochKeyPublisher: Sendable {
    /// Throws unless the publish succeeded.
    func publish(_ record: TMSignedRecord) async throws
}
