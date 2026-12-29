import CryptoKit
import Foundation
import ThalmeshMessaging

/// Opening of envelopes (SPEC 6): receiver rules 1 and 3-6 of envelope.proto.
/// Rule 2 (subject scope), the destination check of rule 6 and rules 7-10 are
/// the caller's.
public enum Opener {
    /// Opens `env` for the keys we hold; `roster` must be the roster of the
    /// header's scope. Throws a `RuleError` naming the rule broken.
    public static func open(_ env: TMEnvelope, keys: any EpochKeyProvider, roster: Roster) throws -> Opened {
        let h = env.header
        guard h.schemaMajor == 1 else {
            throw broke(1, "schema_major is not 1")
        }
        guard h.scope == roster.scope else {
            throw broke(2, "header scope is not the roster's")
        }
        try checkInputs(env)
        var plain = try decrypt(env, keys: keys)
        defer { plain.resetBytes(in: 0..<plain.count) }
        guard let sb = try? TMSignedBody(serializedBytes: plain) else {
            throw broke(3, "SignedBody does not parse")
        }
        let signer = try checkSignature(sb, roster: roster)
        guard let body = try? TMBody(serializedBytes: sb.body) else {
            throw broke(5, "Body does not parse")
        }
        guard body.node == signer else {
            throw broke(5, "signer is not Body.node")
        }
        try checkHeaderBinding(h, body)
        return Opened(body: body, bodyBytes: sb.body, signerNode: signer)
    }

    private static func broke(_ rule: Int, _ message: String) -> RuleError {
        RuleError(rule: rule, message: message)
    }

    /// The parts of rule 3 that need no crypto, before any is done: a known
    /// suite, a known size bucket, a 12-byte nonce, and header fields the AAD
    /// can bind (scope token, 16-byte envelope_id).
    private static func checkInputs(_ env: TMEnvelope) throws {
        guard env.payload.suite == .hpkeP256Sha256Aes256Gcm else {
            throw broke(3, "unknown suite")
        }
        guard SizeBuckets.size(of: env.header.sizeBucket) != 0 else {
            throw broke(3, "unknown size bucket")
        }
        guard env.payload.nonce.count == 12 else {
            throw broke(3, "nonce is not 12 bytes")
        }
        guard (try? HeaderBinding.aad(env.header)) != nil else {
            throw broke(3, "header scope or envelope_id malformed")
        }
    }

    /// The rest of rule 3: a wrap for one of our keys that opens, a
    /// ciphertext that opens, and a plaintext of exactly the header's bucket
    /// size.
    private static func decrypt(_ env: TMEnvelope, keys: any EpochKeyProvider) throws -> Data {
        let p = env.payload
        guard let aad = try? HeaderBinding.aad(env.header) else {
            throw broke(3, "header scope or envelope_id malformed")
        }
        for w in p.recipients {
            // The provider is not trusted: the key it returns must be the one named.
            guard let id = KeyID(bytes: w.epochKeyID), let key = keys.epochKey(id: id), key.id == id else {
                continue
            }
            return try openWith(key, w, env.header, aad, p)
        }
        throw broke(3, "no wrap for a key we hold")
    }

    private static func openWith(
        _ key: EpochKey,
        _ w: TMRecipientWrap,
        _ h: TMRoutingHeader,
        _ aad: Data,
        _ p: TMSealedPayload
    ) throws -> Data {
        let info = HeaderBinding.wrapInfo(scope: h.scope, epochKeyID: w.epochKeyID)
        guard var recipient = try? HPKE.Recipient(
                privateKey: key.privateKey,
                ciphersuite: .P256_SHA256_AES_GCM_256,
                info: info,
                encapsulatedKey: w.enc),
              var contentKey = try? recipient.open(w.wrappedKey, authenticating: aad)
        else {
            throw broke(3, "wrap does not open")
        }
        defer { contentKey.resetBytes(in: 0..<contentKey.count) }
        guard contentKey.count == 32 else {
            throw broke(3, "wrap does not open")
        }
        guard let nonce = try? AES.GCM.Nonce(data: p.nonce) else {
            throw broke(3, "nonce is not 12 bytes")
        }
        guard p.ciphertext.count >= 16,
              let box = try? AES.GCM.SealedBox(
                nonce: nonce,
                ciphertext: p.ciphertext.dropLast(16),
                tag: p.ciphertext.suffix(16)),
              let plain = try? AES.GCM.open(box, using: SymmetricKey(data: contentKey), authenticating: aad)
        else {
            throw broke(3, "ciphertext does not open")
        }
        guard plain.count == SizeBuckets.size(of: h.sizeBucket) else {
            throw broke(3, "plaintext is not exactly its size bucket")
        }
        return plain
    }

    /// Rule 4; returns the signer's node id.
    private static func checkSignature(_ sb: TMSignedBody, roster: Roster) throws -> String {
        let sig = sb.signature
        guard sig.algorithm == .ecdsaP256Sha256 else {
            throw broke(4, "unknown signature algorithm")
        }
        guard let id = KeyID(bytes: sig.keyID) else {
            throw broke(4, "bad key id")
        }
        guard let node = roster.byKeyID(id) else {
            throw broke(4, "signer is not an enrolled, unrevoked node")
        }
        guard node.publicKey.verify(context: HeaderBinding.bodyContext, message: sb.body, signature: sig.value) else {
            throw broke(4, "signature does not verify")
        }
        return node.record.nodeID
    }

    /// The header half of rule 6.
    private static func checkHeaderBinding(_ h: TMRoutingHeader, _ b: TMBody) throws {
        if b.envelopeID != h.envelopeID {
            throw broke(6, "envelope_id differs from the header's")
        }
        if b.scope != h.scope || b.once != h.once {
            throw broke(6, "scope or once differs from the header's")
        }
        if HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: b.expiresAtUnixMs) != h.expiresAtUnixMs {
            throw broke(6, "header expiry is not the body's rounded up to the minute")
        }
    }
}
