import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

extension Receiver {
    /// Takes one message pulled from the mailbox: verifies it, files it and hands it over or holds it.
    ///
    /// The checks run in this order: restore, parse, schema (before scope), scope, open (rules 3 to 6),
    /// destination, `sent_at`, seq limit, expiry (rule 7), then the ack kind or filing. A refusal is never
    /// acked. The caller acks the hub message unless the result is a retryable drop (`DropReason.isRetryable`:
    /// `restore`, `store`), where nothing was filed and the hub should deliver it again.
    public func receive(payload: Data, subject: String, now: Int64) async -> ReceiveOutcome {
        let outcome = await process(payload, subject: subject, now: now)
        count(outcome.result.name)
        return outcome
    }

    private func process(_ payload: Data, subject: String, now: Int64) async -> ReceiveOutcome {
        guard await ensureRestored(now: now) else {
            return .dropped(.restore)
        }
        guard let env = try? TMEnvelope(serializedBytes: payload) else {
            return .dropped(.malformed)
        }
        guard env.header.schemaMajor == 1 else {
            return .dropped(.schema)
        }
        guard subject.split(separator: ".").first.map(String.init) == scope, env.header.scope == scope else {
            return .dropped(.scope)
        }
        let opened: Opened
        do {
            opened = try Opener.open(env, keys: keys, roster: roster)
        } catch let error as RuleError {
            return .dropped(DropReason(rule: error))
        } catch {
            return .dropped(.malformed)
        }
        return await accept(opened, subject: subject, now: now)
    }

    /// What follows a successful open.
    private func accept(_ opened: Opened, subject: String, now: Int64) async -> ReceiveOutcome {
        let body = opened.body
        guard isForMe(body, subject: subject) else {
            return .dropped(.destination)
        }
        guard body.sentAtUnixMs >= 0 else {
            return .dropped(.sentAt)
        }
        if !body.unordered, body.seq > ReceiverLimits.maxSeq {
            return .dropped(.seq)
        }
        if TMReceiverRules.expired(sentAt: body.sentAtUnixMs, expiresAt: body.expiresAtUnixMs, now: now) {
            if !body.unordered {
                await useUpSeq(body, now: now)
            }
            return .dropped(.expired)
        }
        if body.kind == TMKinds.ack {
            return await takeAck(body)
        }
        let filed = FiledBody(opened: opened, scope: scope, signer: signerKeyID(of: opened), now: now)
        return body.unordered ? await receiveUnordered(filed) : await receiveOrdered(filed)
    }

    /// The destination half of rule 6: the subject is the one this destination maps to, and it is ours.
    private func isForMe(_ body: TMBody, subject: String) -> Bool {
        switch body.destination.target {
        case .mailbox(let box):
            return box == mailbox && subject == (try? TMSubjects.nodeMailbox(scope: scope, mailbox: box))
        case .role(let role):
            return roles.contains(role) && subject == (try? TMSubjects.roleMailbox(scope: scope, role: role))
        case nil:
            return false
        }
    }

    /// The key id of the identity key that signed `opened`, as stored with the entry.
    private func signerKeyID(of opened: Opened) -> Data {
        roster.node(opened.signerNode)?.keyID.bytes ?? Data()
    }

    private func takeAck(_ body: TMBody) async -> ReceiveOutcome {
        guard let ack = try? TMDeliveryAck(serializedBytes: body.payload) else {
            return .dropped(.malformed)
        }
        await ackSink.acked(ack.envelopeIds, by: body.node, scope: scope)
        return ReceiveOutcome(result: .ack)
    }

    /// The outcome for a body that got through the checks, with the sender to ack.
    func outcome(_ result: ReceiveResult, for body: TMBody) -> ReceiveOutcome {
        ReceiveOutcome(result: result, ackTo: AckTarget(node: body.node, envelopeID: body.envelopeID))
    }
}
