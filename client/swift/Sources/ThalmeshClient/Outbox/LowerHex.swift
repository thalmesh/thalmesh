import Foundation

extension Data {
    /// Lowercase hex, the form of the hub's dedup id.
    var lowerHex: String {
        map { String(format: "%02x", $0) }.joined()
    }
}
