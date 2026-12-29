import CryptoKit
import Foundation
import ThalmeshClient

/// The app.json the test harness writes. Every value comes from there.
struct DriverConfig: Decodable {
    struct RosterEntry: Decodable {
        let nodeID: String
        let mailbox: String
        let identityPublicKey: String
        let epochKeyID: String?
        let epochPublicKey: String

        enum CodingKeys: String, CodingKey {
            case nodeID = "node_id"
            case mailbox
            case identityPublicKey = "identity_public_key"
            case epochKeyID = "epoch_key_id"
            case epochPublicKey = "epoch_public_key"
        }
    }

    let scope: String
    let node: String
    let mailbox: String
    let nkeySeed: String
    let caFile: String
    let hubs: [String]
    let identityPrivateKey: String
    let epochPrivateKey: String
    let roster: [RosterEntry]

    enum CodingKeys: String, CodingKey {
        case scope, node, mailbox, hubs, roster
        case nkeySeed = "nkey_seed"
        case caFile = "ca_file"
        case identityPrivateKey = "identity_private_key"
        case epochPrivateKey = "epoch_private_key"
    }

    static func load(path: String) throws -> DriverConfig {
        try JSONDecoder().decode(DriverConfig.self, from: Data(contentsOf: URL(fileURLWithPath: path)))
    }

    func scopeConfig() throws -> ScopeConfig {
        let urls = try hubs.map { text -> URL in
            guard let url = URL(string: text) else {
                throw DriverError.bad("hub url \(text)")
            }
            return url
        }
        // The hub created the durable consumer mb-<mailbox>; createConsumerIfMissing stays false.
        // Short pull expiry so the driver notices the quiet period and its deadline promptly.
        return ScopeConfig(
            scope: scope, mailbox: mailbox, hubs: HubList(urls), credential: .nkeySeed(nkeySeed),
            rootCertificate: URL(fileURLWithPath: caFile), fetchExpires: 1)
    }

    func signingIdentity() throws -> SoftwareSigningIdentity {
        SoftwareSigningIdentity(
            privateKey: try P256.Signing.PrivateKey(rawRepresentation: try DriverConfig.hex(identityPrivateKey)))
    }

    func epochKeys() throws -> InMemoryEpochKeyStore {
        let store = InMemoryEpochKeyStore()
        store.add(try P256.KeyAgreement.PrivateKey(rawRepresentation: try DriverConfig.hex(epochPrivateKey)))
        return store
    }

    func staticRoster() throws -> StaticRoster {
        var nodes: [RosterNode] = []
        var epochs: [String: P256.KeyAgreement.PublicKey] = [:]
        for entry in roster {
            let identity = try P256.Signing.PublicKey(x963Representation: try DriverConfig.hex(entry.identityPublicKey))
            nodes.append(RosterNode(nodeID: entry.nodeID, mailbox: entry.mailbox, identityKey: identity))
            epochs[entry.nodeID] = try P256.KeyAgreement.PublicKey(
                x963Representation: try DriverConfig.hex(entry.epochPublicKey))
        }
        return StaticRoster(scope: scope, nodes: nodes, epochKeys: epochs)
    }

    static func hex(_ text: String) throws -> Data {
        var data = Data()
        var index = text.startIndex
        while index < text.endIndex {
            guard let next = text.index(index, offsetBy: 2, limitedBy: text.endIndex),
                let byte = UInt8(text[index..<next], radix: 16)
            else {
                throw DriverError.bad("hex value")
            }
            data.append(byte)
            index = next
        }
        return data
    }
}

enum DriverError: Error, CustomStringConvertible {
    case bad(String)
    case usage(String)

    var description: String {
        switch self {
        case .bad(let what): return "bad config: \(what)"
        case .usage(let what): return "usage: \(what)"
        }
    }
}
