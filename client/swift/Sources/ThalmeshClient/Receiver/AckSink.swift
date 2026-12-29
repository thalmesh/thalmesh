import Foundation

/// Where the receiver hands the end-to-end acks it receives (messages of kind `ack`).
public protocol AckSink: Sendable {
    /// Node `node` confirms it received the envelopes `envelopeIDs`. The receiver passes the verified signer, so
    /// the sink must settle only envelopes it addressed to that node.
    func acked(_ envelopeIDs: [Data], by node: String, scope: String) async
}
