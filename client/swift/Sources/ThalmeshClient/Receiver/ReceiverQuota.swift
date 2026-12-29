import Foundation

/// What one sender node may hold waiting on ordered lanes, and how big a restore page is. Every value is
/// at least 1: a 0 would stop the receiver from holding anything or from restoring (a page of 0 reads nothing
/// and would end the restore at once), so the initializer raises it to 1.
public struct ReceiverQuota: Sendable, Equatable {
    /// The most Body bytes one sender may have waiting.
    public let bytes: Int
    /// The most Bodies one sender may have waiting.
    public let count: Int
    /// How many entries one store read returns while restoring.
    public let restorePage: Int

    /// Creates a quota; values below 1 become 1.
    public init(bytes: Int, count: Int, restorePage: Int) {
        self.bytes = max(1, bytes)
        self.count = max(1, count)
        self.restorePage = max(1, restorePage)
    }

    /// The limits of `ReceiverLimits`.
    public static let standard = ReceiverQuota(
        bytes: ReceiverLimits.maxWaitingBytesPerSender,
        count: ReceiverLimits.maxWaitingPerSender,
        restorePage: ReceiverLimits.restorePageSize)
}
