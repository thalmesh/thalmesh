import Foundation

/// Where the receiver hands verified messages. Delivery is at least once: a kill between `deliver` and the
/// receiver's bookkeeping hands the same message over again after a restart, so the sink must cope with that.
public protocol DeliverySink: Sendable {
    /// Takes one message, in lane order for ordered lanes. The receiver does not wait for the app to finish
    /// with it beyond this call, so return only once the message is kept.
    ///
    /// Throwing says it was not kept. The receiver counts `deliver.failed`, goes on, and hands the message over
    /// again after the next restart. It does not hold the lane, so a later message can arrive before the
    /// repeated one. A sink that cannot fail may leave out `throws`.
    func deliver(_ delivery: Delivery) async throws
}
