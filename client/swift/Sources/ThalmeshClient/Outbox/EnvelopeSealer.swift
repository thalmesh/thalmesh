import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// Seals bodies for other nodes of a scope. The client writes no crypto: signing, padding and sealing are
/// `ThalmeshIdentity`'s `Sealer`, so its sender rules apply as they are: `sent_at` is above 0, and the expiry is
/// 0 (the 7-day default) or between `sent_at` and `sent_at` plus 7 days. A body outside them is refused with
/// `SendError.badBody`.
public struct EnvelopeSealer: Sendable {
    /// This node's id in the scope.
    public let node: String
    private let signer: any IdentitySigner

    /// Creates a sealer for `node`, which signs with `signer`.
    public init(node: String, signer: any IdentitySigner) {
        self.node = node
        self.signer = signer
    }

    /// Runs the checks of `seal` that need no clock or seq, so a caller can refuse a message before it takes a seq.
    public func check(_ body: TMBody, to target: String, roster: Roster) throws {
        _ = try resolve(body, to: target, roster: roster)
    }

    /// Stamps `envelope_id` (16 random bytes), `scope`, the destination mailbox, this `node`, `seq` (0 on an
    /// unordered lane) and `sent_at` = `now` into `body`, then seals it to the target's current epoch key.
    /// - Throws: `SendError`, or `IdentityError.tooLarge` for a body that fits no size bucket.
    public func seal(_ body: TMBody, to target: String, seq: UInt64, now: Int64, roster: Roster) throws -> SealedMessage {
        let (mailbox, recipient) = try resolve(body, to: target, roster: roster)
        guard body.unordered || seq > 0 else {
            throw SendError.badBody("an ordered lane starts at seq 1")
        }
        var stamped = body
        stamped.envelopeID = Data((0..<16).map { _ in UInt8.random(in: 0...255) })
        stamped.scope = roster.scope
        stamped.destination = TMDestination.with { $0.mailbox = mailbox }
        stamped.node = node
        stamped.seq = body.unordered ? 0 : seq
        stamped.sentAtUnixMs = now
        let envelope: TMEnvelope
        do {
            envelope = try Sealer.seal(body: try stamped.serializedData(), recipients: [recipient], signer: signer)
        } catch IdentityError.sender {
            throw SendError.badBody("sent_at must be above 0 and the expiry within sent_at plus 7 days")
        }
        return SealedMessage(
            payload: try envelope.serializedData(),
            subject: try TMSubjects.nodeMailbox(scope: roster.scope, mailbox: mailbox),
            envelopeID: stamped.envelopeID,
            deadline: TMReceiverRules.deadline(sentAt: now, expiresAt: stamped.expiresAtUnixMs))
    }

    private func resolve(_ body: TMBody, to target: String, roster: Roster) throws -> (String, SealRecipient) {
        guard body.envelopeID.isEmpty, body.seq == 0, body.node.isEmpty else {
            throw SendError.stampedField
        }
        guard TMSubjects.isValidKind(body.kind), !body.lane.isEmpty else {
            throw SendError.badBody("a body needs a valid kind and a lane")
        }
        guard let view = roster.node(target) else {
            throw SendError.unknownNode(target)
        }
        guard let key = roster.currentEpochKey(target) else {
            throw SendError.noEpochKey(target)
        }
        return (view.record.mailbox, SealRecipient(epochKeyID: key.epochKeyID, publicKey: key.publicKey))
    }
}
