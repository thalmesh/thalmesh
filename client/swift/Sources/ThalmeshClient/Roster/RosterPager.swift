import Foundation
import ThalmeshMessaging

/// Pages through `{scope}.hub.roster.get` for one pull: each ask continues after the last chunk's revision, and
/// the pull ends with `rosterIncomplete` at the limits of `HubRoster` or when a hub's revision does not advance.
struct RosterPager: Sendable {
    let transport: any MailboxTransport
    let subject: String
    let timeout: TimeInterval

    func run() async throws -> ([TMSignedRecord], UInt64) {
        var records: [TMSignedRecord] = []
        var revision: UInt64 = 0
        var bytes = 0
        for _ in 0..<HubRoster.maxChunks {
            var ask = TMRosterGet()
            ask.afterRevision = revision
            let reply = try await transport.request(subject: subject, payload: try ask.serializedData(), timeout: timeout)
            guard reply.count <= HubRoster.maxChunkBytes else {
                throw ThalmeshClientError.rosterIncomplete("a chunk of \(reply.count) bytes")
            }
            bytes += reply.count
            guard bytes <= HubRoster.maxPullBytes else {
                throw ThalmeshClientError.rosterIncomplete("more than \(HubRoster.maxPullBytes) bytes")
            }
            let chunk = try TMRosterChunk(serializedBytes: reply)
            records += chunk.records
            if !chunk.more {
                return (records, max(revision, chunk.revision))
            }
            guard chunk.revision > revision else {
                throw ThalmeshClientError.rosterIncomplete("the revision did not advance past \(revision)")
            }
            revision = chunk.revision
        }
        throw ThalmeshClientError.rosterIncomplete("more than \(HubRoster.maxChunks) chunks")
    }
}
