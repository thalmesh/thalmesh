import Foundation
import SwiftProtobuf
import ThalmeshMessaging

/// Signing and checking of roster records (contracts 1.4).
public enum RosterRecord {
    /// The signature context of every roster record.
    public static let context = "thalmesh.v1.RosterRecord"

    /// `u8(type) || record`; the context is added by the signature input.
    public static func signatureInput(type: TMRecordType, record: Data) -> Data {
        var out = Data([UInt8(truncatingIfNeeded: type.rawValue)])
        out.append(record)
        return out
    }

    /// Serializes `message` and signs it as a record of `type`.
    public static func sign<M: Message>(signer: any IdentitySigner, type: TMRecordType, message: M) throws -> TMSignedRecord {
        try sign(signer: signer, type: type, record: message.serializedData())
    }

    /// Signs already serialized record bytes as a record of `type`.
    public static func sign(signer: any IdentitySigner, type: TMRecordType, record: Data) throws -> TMSignedRecord {
        guard type.rawValue > 0, type.rawValue <= 255 else {
            throw IdentityError.badRecordType
        }
        let value = try signer.signNormalized(context: context, message: signatureInput(type: type, record: record))
        var out = TMSignedRecord()
        out.type = type
        out.record = record
        out.signature = TMSignature.with {
            $0.algorithm = .ecdsaP256Sha256
            $0.keyID = signer.publicKey.keyID.bytes
            $0.value = value
        }
        return out
    }

    /// The record's signer key id, or nil when the algorithm is unknown or
    /// the key id is not 16 bytes.
    static func signerID(_ sr: TMSignedRecord) -> KeyID? {
        guard sr.signature.algorithm == .ecdsaP256Sha256 else {
            return nil
        }
        return KeyID(bytes: sr.signature.keyID)
    }

    /// Whether `sr`'s signature names `pub`'s key id and verifies under it.
    static func verified(_ sr: TMSignedRecord, by pub: IdentityPublicKey) -> Bool {
        guard let id = signerID(sr), id == pub.keyID else {
            return false
        }
        return pub.verify(
            context: context,
            message: signatureInput(type: sr.type, record: sr.record),
            signature: sr.signature.value)
    }
}
