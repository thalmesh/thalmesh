import CryptoKit
import Foundation
import ThalmeshMessaging

/// Finds the receiver's own epoch key by id. Keys are found by the id a wrap
/// names, never by trying.
public protocol EpochKeyProvider {
    func epochKey(id: KeyID) -> EpochKey?
}
