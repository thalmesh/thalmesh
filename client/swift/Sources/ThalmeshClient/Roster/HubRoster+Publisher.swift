import ThalmeshIdentity
import ThalmeshMessaging

/// The app publishes its epoch keys to the hub with a put. Rotation publishes the newest key on every call, so
/// the hub's `superseded` (that record is already stored) counts as published.
extension HubRoster: AsyncEpochKeyPublisher {
    public func publish(_ record: TMSignedRecord) async throws {
        do {
            try await put(record)
        } catch ThalmeshClientError.rosterPutRefused(let reason) where reason == "superseded" {
            return
        }
    }
}
