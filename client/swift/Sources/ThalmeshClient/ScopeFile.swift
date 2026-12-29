import Foundation

/// The scope file a completed pairing writes: `<state>/scopes/<scope>.json`.
///
/// Lists in the file may be JSON `null`; they decode as nil.
public struct ScopeFile: Codable, Equatable, Sendable {
    /// The scope id.
    public var scope: String
    /// Hex of the scope root's public key, the trust anchor.
    public var rootPublicKey: String
    /// This device's node id.
    public var nodeID: String
    /// `app` or `node`.
    public var kind: String
    /// This device's mailbox id.
    public var mailbox: String
    /// The NATS user (public NKEY) of this device.
    public var natsUser: String
    /// The scope's hubs.
    public var hubs: [ScopeFileHub]?
    /// The hub CA, relative to the folder of the scope file (an absolute path is kept as it is).
    public var caFile: String?

    /// Builds a scope file, e.g. from a completed pairing (it is `Codable`: encode it as JSON to store it).
    public init(
        scope: String,
        rootPublicKey: String,
        nodeID: String,
        kind: String,
        mailbox: String,
        natsUser: String,
        hubs: [ScopeFileHub]?,
        caFile: String? = nil
    ) {
        self.scope = scope
        self.rootPublicKey = rootPublicKey
        self.nodeID = nodeID
        self.kind = kind
        self.mailbox = mailbox
        self.natsUser = natsUser
        self.hubs = hubs
        self.caFile = caFile
    }

    enum CodingKeys: String, CodingKey {
        case scope
        case rootPublicKey = "root_public_key"
        case nodeID = "node_id"
        case kind
        case mailbox
        case natsUser = "nats_user"
        case hubs
        case caFile = "ca_file"
    }

    /// Reads and parses a scope file. Throws `invalidScopeFile` when it is missing or not valid.
    public static func read(from url: URL) throws -> ScopeFile {
        let data: Data
        do {
            data = try Data(contentsOf: url)
        } catch {
            throw ThalmeshClientError.invalidScopeFile("cannot read \(url.path): \(error.localizedDescription)")
        }
        do {
            return try JSONDecoder().decode(ScopeFile.self, from: data)
        } catch {
            throw ThalmeshClientError.invalidScopeFile("cannot parse \(url.path): \(error)")
        }
    }
}
