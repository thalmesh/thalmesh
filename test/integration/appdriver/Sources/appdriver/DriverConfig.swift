import Foundation
import ThalmeshClient
import ThalmeshIdentity

/// The app.json the test harness writes. Every value comes from there.
struct DriverConfig: Decodable {
    let scope: String
    let node: String
    let mailbox: String
    let nkeySeed: String
    let caFile: String
    let hubs: [String]
    let identityPrivateKey: String
    let epochPrivateKey: String
    let rootPublicKey: String

    enum CodingKeys: String, CodingKey {
        case scope, node, mailbox, hubs
        case nkeySeed = "nkey_seed"
        case caFile = "ca_file"
        case identityPrivateKey = "identity_private_key"
        case epochPrivateKey = "epoch_private_key"
        case rootPublicKey = "root_public_key"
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
            scope: scope, mailbox: mailbox, hubs: HubList(urls: urls), credential: .nkeySeed(nkeySeed),
            rootCertificate: URL(fileURLWithPath: caFile), fetchExpires: 1)
    }

    func signer() throws -> SoftwareSigner {
        try SoftwareSigner(scalar: DriverConfig.hex(identityPrivateKey))
    }

    func epochKeys() throws -> OneEpochKey {
        // The key's creation time only orders keys; the driver holds one.
        OneEpochKey(key: try EpochKey(scalar: DriverConfig.hex(epochPrivateKey), createdAtUnixMs: 0))
    }

    /// The scope's pinned root key: the roster is pulled from the hub and verified against it.
    func rootKey() throws -> RootKey {
        RootKey(scope: scope, publicKey: try IdentityPublicKey(sec1: DriverConfig.hex(rootPublicKey)))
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
