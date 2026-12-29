import Foundation

/// Where the receiver hands verified messages. Delivery is at least once: a kill between `deliver` and the
/// receiver's bookkeeping hands the same message over again after a restart, so the sink must cope with that.
public protocol DeliverySink: Sendable {
    /// Takes one message, in lane order for ordered lanes. The receiver does not wait for the app to finish
    /// with it beyond this call.
    func deliver(_ delivery: Delivery) async
}
