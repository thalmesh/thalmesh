import Foundation

/// How this device proves its NKEY to the hub.
public enum NatsCredential: Sendable, CustomStringConvertible {
    /// The NKEY seed itself.
    case nkeySeed(String)
    /// A file holding the NKEY seed.
    case nkeySeedFile(URL)

    /// Never prints a seed; a seed file is shown by its path.
    public var description: String {
        switch self {
        case .nkeySeed:
            return "nkeySeed(<redacted>)"
        case .nkeySeedFile(let url):
            return "nkeySeedFile(\(url.path))"
        }
    }
}
