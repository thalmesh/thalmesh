import CryptoKit
import Foundation

/// RFC 9180 base mode, single shot, for DHKEM(P-256, HKDF-SHA256) /
/// HKDF-SHA256 / AES-256-GCM, sender side only. It is written out because the
/// ephemeral key must be an input (the shared vectors need byte-identical
/// envelopes from the same randoms) and CryptoKit's `HPKE.Sender` draws its
/// own. The receiver side uses CryptoKit's `HPKE.Recipient`.
enum HPKESender {
    private static let kemSuite = Data([0x4b, 0x45, 0x4d, 0x00, 0x10])  // "KEM" || I2OSP(16, 2)
    private static let hpkeSuite = Data([0x48, 0x50, 0x4b, 0x45, 0x00, 0x10, 0x00, 0x01, 0x00, 0x02])  // "HPKE" || kem, kdf, aead ids

    static func labeledExtract(suite: Data, salt: Data, label: String, ikm: Data) -> Data {
        let input = Data("HPKE-v1".utf8) + suite + Data(label.utf8) + ikm
        return Data(HKDF<SHA256>.extract(inputKeyMaterial: SymmetricKey(data: input), salt: salt))
    }

    static func labeledExpand(suite: Data, prk: Data, label: String, info: Data, length: Int) -> Data {
        let labeled = Data([UInt8(length >> 8), UInt8(length & 0xff)])
            + Data("HPKE-v1".utf8) + suite + Data(label.utf8) + info
        let okm = HKDF<SHA256>.expand(
            pseudoRandomKey: prk,
            info: labeled,
            outputByteCount: length)
        return okm.withUnsafeBytes { Data($0) }
    }

    /// Encapsulates to `recipient` with the ephemeral key `ephemeral` and
    /// seals `plaintext` with `aad` under the derived key (sequence number 0).
    /// Returns `enc` and the ciphertext with its tag.
    static func seal(
        to recipient: P256.KeyAgreement.PublicKey,
        ephemeral: P256.KeyAgreement.PrivateKey,
        info: Data,
        aad: Data,
        plaintext: Data
    ) throws -> (enc: Data, ciphertext: Data) {
        let dh = try ephemeral.sharedSecretFromKeyAgreement(with: recipient).withUnsafeBytes { Data($0) }
        let enc = ephemeral.publicKey.x963Representation
        let kemContext = enc + recipient.x963Representation
        let eaePRK = labeledExtract(suite: kemSuite, salt: Data(), label: "eae_prk", ikm: dh)
        let shared = labeledExpand(suite: kemSuite, prk: eaePRK, label: "shared_secret", info: kemContext, length: 32)

        let pskIDHash = labeledExtract(suite: hpkeSuite, salt: Data(), label: "psk_id_hash", ikm: Data())
        let infoHash = labeledExtract(suite: hpkeSuite, salt: Data(), label: "info_hash", ikm: info)
        let context = Data([0x00]) + pskIDHash + infoHash  // mode_base
        let secret = labeledExtract(suite: hpkeSuite, salt: shared, label: "secret", ikm: Data())
        let key = labeledExpand(suite: hpkeSuite, prk: secret, label: "key", info: context, length: 32)
        let nonce = labeledExpand(suite: hpkeSuite, prk: secret, label: "base_nonce", info: context, length: 12)

        let box = try AES.GCM.seal(
            plaintext,
            using: SymmetricKey(data: key),
            nonce: AES.GCM.Nonce(data: nonce),
            authenticating: aad)
        return (enc, box.ciphertext + box.tag)
    }
}
