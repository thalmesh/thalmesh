import Foundation

/// Why a message could not be sealed for sending.
public enum SendError: Error, Equatable {
    /// The destination node is not in the roster (never paired, or revoked).
    case unknownNode(String)
    /// The destination node has no current epoch key to seal to.
    case noEpochKey(String)
    /// The caller set `envelope_id`, `seq` or `node`; the sender stamps those itself.
    case stampedField
    /// The body is unusable; the text says why.
    case badBody(String)
}
