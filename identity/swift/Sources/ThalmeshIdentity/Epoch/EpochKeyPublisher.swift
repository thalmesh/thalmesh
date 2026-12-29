import Foundation
import ThalmeshMessaging

/// Writes a record to the scope's ROSTER bucket (key `epoch.<node id>`) on
/// every hub it can reach. It is the boundary to the app's networking.
public protocol EpochKeyPublisher {
    /// Throws unless the publish succeeded.
    func publish(_ record: TMSignedRecord) throws
}
