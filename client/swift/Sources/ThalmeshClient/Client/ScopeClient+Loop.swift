import Foundation

extension ScopeClient {
    func run() async {
        var failures = 0
        var isFirstTurn = true
        while !Task.isCancelled {
            do {
                try await transport.connect()
                let quiet = try await pull()
                if failures > 0 || kickPending {
                    failures = 0
                    kickPending = false
                    // A store error stops the pass; the periodic resend carries on later.
                    try? await outbox.kickAll(now: clock())
                } else if isFirstTurn {
                    try? await outbox.kickUnpublished(now: clock())
                }
                isFirstTurn = false
                await periodic(quiet: quiet)
            } catch {
                if Task.isCancelled {
                    return
                }
                failures += 1
                kickPending = true
                try? await sleep(timing.backoff(afterFailures: failures))
            }
        }
    }

    /// Pulls once and returns whether the mailbox was quiet. A hub message is acked after the receiver
    /// returned, so a refused envelope is not delivered again; capacity drops are acked too (a redelivery
    /// would hold the message in the hub's pending window and the sender resends anyway). A retryable drop
    /// (`DropReason.isRetryable`: inbox not restored, filing failed) is left for the hub to redeliver, until
    /// the hub has delivered it `maxRedeliveries` times; then it is acked and counted as `redelivery.capped`.
    private func pull() async throws -> Bool {
        let mails = try await transport.fetch()
        await receiver.linked(now: clock())
        for mail in mails {
            let now = clock()
            let outcome = await receiver.receive(payload: mail.payload, subject: mail.subject, now: now)
            if let target = outcome.ackTo {
                await batcher.add(target, now: now)
            }
            if shouldAck(mail, outcome) {
                try? await mail.ack()
            }
        }
        return mails.isEmpty
    }

    private func shouldAck(_ mail: InboundMail, _ outcome: ReceiveOutcome) -> Bool {
        guard case .dropped(let reason) = outcome.result, reason.isRetryable else {
            return true
        }
        if mail.delivered >= timing.maxRedeliveries {
            counters["redelivery.capped", default: 0] += 1
            return true
        }
        return false
    }

    private func periodic(quiet: Bool) async {
        let now = clock()
        if isDue(lastStep, timing.step, now) {
            lastStep = now
            await batcher.flushDue(now: now)
            await receiver.tick(now: now)
        }
        if isDue(lastResend, timing.resend, now) {
            lastResend = now
            // A store error stops the pass; the next one carries on.
            try? await outbox.resendDue(now: now)
        }
        if quiet, isDue(lastHome, timing.returnHome, now) {
            lastHome = now
            _ = await transport.returnHome()
        }
    }

    private func isDue(_ last: Int64?, _ interval: Int64, _ now: Int64) -> Bool {
        guard let last else {
            return true
        }
        return hasElapsed(interval, since: last, now: now)
    }
}
