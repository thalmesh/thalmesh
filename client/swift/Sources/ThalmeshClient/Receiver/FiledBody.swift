import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// A verified envelope on its way into the inbox.
struct FiledBody {
    let opened: Opened
    let scope: String
    /// The key id (16 bytes) of the identity key that signed it.
    let signer: Data
    let now: Int64

    var body: TMBody {
        opened.body
    }

    /// `<scope>.<node>.<lowercase hex envelope_id>`; the origin id plays no part in dedup.
    var key: String {
        Self.key(scope: scope, node: body.node, envelopeID: body.envelopeID)
    }

    var lane: LaneKey {
        LaneKey(scope: scope, node: body.node, lane: body.lane)
    }

    var isKnownKind: Bool {
        TMKinds.all.contains(body.kind)
    }

    /// The inbox entry for it; `seq` is 0 on an unordered lane.
    var entry: InboxEntry {
        InboxEntry(
            key: key,
            lane: lane,
            seq: body.unordered ? 0 : body.seq,
            filedAt: now,
            body: opened.bodyBytes,
            signer: signer)
    }

    static func key(scope: String, node: String, envelopeID: Data) -> String {
        "\(scope).\(node).\(envelopeID.map { String(format: "%02x", $0) }.joined())"
    }
}
