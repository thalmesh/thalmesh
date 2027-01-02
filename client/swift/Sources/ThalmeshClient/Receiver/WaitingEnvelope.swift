import Foundation

/// An envelope that waits in its lane by key only; the Body is in the store.
struct WaitingEnvelope {
    let key: String
    let bytes: Int
    let deadline: Int64
}
