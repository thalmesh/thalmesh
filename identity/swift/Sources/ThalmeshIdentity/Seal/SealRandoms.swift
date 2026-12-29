import CryptoKit
import Foundation
import ThalmeshMessaging

/// Every random input of a seal. Production draws them with `generate`; the
/// shared vectors fix them so that Go, C# and Swift produce byte-identical
/// envelopes. Internal on purpose: sealing twice with the same randoms would
/// reuse an AES-GCM nonce under the same key.
struct SealRandoms {
    /// 32 bytes.
    var contentKey: Data
    /// 12 bytes.
    var nonce: Data
    /// One 32-byte P-256 scalar per recipient.
    var ephemeral: [Data]

    /// Draws randoms for `recipients` recipients from the CSPRNG.
    static func generate(recipients: Int) -> SealRandoms {
        SealRandoms(
            contentKey: SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) },
            nonce: Data(AES.GCM.Nonce()),
            ephemeral: (0..<recipients).map { _ in P256.KeyAgreement.PrivateKey().rawRepresentation })
    }

    /// Zeroes the secret bytes (best effort: other copies are not reached).
    mutating func clear() {
        contentKey.resetBytes(in: 0..<contentKey.count)
        for i in ephemeral.indices {
            ephemeral[i].resetBytes(in: 0..<ephemeral[i].count)
        }
    }
}
