import CryptoKit
import Foundation
import ThalmeshMessaging

/// Sealing of envelopes (contracts 1.6, SPEC 6).
public enum Sealer {
    /// The longest a Body may live: expiry at most sent_at + 7 days.
    public static let maxLifeMs: Int64 = 7 * 24 * 60 * 60 * 1000

    /// Checks the Body against the sender rules, derives the routing header
    /// from it (schema 1, scope, envelope_id, once, expiry rounded up to the
    /// minute) and seals with fresh randoms that are cleared afterwards.
    /// v1 senders pass exactly one recipient. Throws `IdentityError.sender`
    /// for a Body no receiver would accept, `.tooLarge` for one that fits no
    /// bucket exactly.
    public static func seal(body: Data, recipients: [SealRecipient], signer: any IdentitySigner) throws -> TMEnvelope {
        let derived = try header(for: body)
        var rnd = SealRandoms.generate(recipients: recipients.count)
        defer { rnd.clear() }
        return try seal(body: body, header: derived, recipients: recipients, signer: signer, randoms: rnd)
    }

    /// The routing header for a serialized Body (size_bucket is set by the
    /// seal). The sender rules: a 16-byte envelope_id, a scope token, sent_at
    /// set, and an expiry that is 0 (the 7-day default) or between sent_at and
    /// sent_at + 7 days, with a header form.
    public static func header(for body: Data) throws -> TMRoutingHeader {
        guard let b = try? TMBody(serializedBytes: body),
              b.envelopeID.count == 16, RosterFields.isScope(b.scope), b.sentAtUnixMs > 0,
              let headerExpiry = HeaderBinding.headerExpiry(bodyExpiresAtUnixMs: b.expiresAtUnixMs)
        else {
            throw IdentityError.sender
        }
        if b.expiresAtUnixMs != 0, b.expiresAtUnixMs < b.sentAtUnixMs
            || b.expiresAtUnixMs - b.sentAtUnixMs > maxLifeMs {
            throw IdentityError.sender
        }
        var h = TMRoutingHeader()
        h.schemaMajor = 1
        h.scope = b.scope
        h.envelopeID = b.envelopeID
        h.once = b.once
        h.expiresAtUnixMs = headerExpiry
        return h
    }

    /// Signs the body (checked, low S), pads the SignedBody to exactly its
    /// bucket, sets header.size_bucket and encrypts with the header as AAD.
    static func seal(
        body: Data,
        header: TMRoutingHeader,
        recipients: [SealRecipient],
        signer: any IdentitySigner,
        randoms: SealRandoms
    ) throws -> TMEnvelope {
        let signature = try signer.signNormalized(context: HeaderBinding.bodyContext, message: body)
        var signed = TMSignedBody()
        signed.body = body
        signed.signature = TMSignature.with {
            $0.algorithm = .ecdsaP256Sha256
            $0.keyID = signer.publicKey.keyID.bytes
            $0.value = signature
        }
        var (padded, bucket) = try SizeBuckets.pad(signed)
        defer { padded.resetBytes(in: 0..<padded.count) }
        var h = header
        h.sizeBucket = bucket
        return try encrypt(header: h, plaintext: padded, recipients: recipients, randoms: randoms)
    }

    /// Builds the envelope for an already padded plaintext: AES-256-GCM under
    /// the content key with the header AAD, and one HPKE wrap per recipient.
    static func encrypt(
        header: TMRoutingHeader,
        plaintext: Data,
        recipients: [SealRecipient],
        randoms rnd: SealRandoms
    ) throws -> TMEnvelope {
        guard !recipients.isEmpty, rnd.ephemeral.count == recipients.count,
              rnd.contentKey.count == 32, rnd.nonce.count == 12
        else {
            throw IdentityError.badRecipientsOrRandoms
        }
        let aad = try HeaderBinding.aad(header)
        let box = try AES.GCM.seal(
            plaintext,
            using: SymmetricKey(data: rnd.contentKey),
            nonce: AES.GCM.Nonce(data: rnd.nonce),
            authenticating: aad)
        var payload = TMSealedPayload()
        payload.suite = .hpkeP256Sha256Aes256Gcm
        payload.nonce = rnd.nonce
        payload.ciphertext = box.ciphertext + box.tag
        for (rcp, eph) in zip(recipients, rnd.ephemeral) {
            payload.recipients.append(try wrap(scope: header.scope, rcp, ephemeral: eph, aad: aad, contentKey: rnd.contentKey))
        }
        var env = TMEnvelope()
        env.header = header
        env.payload = payload
        return env
    }

    private static func wrap(
        scope: String,
        _ rcp: SealRecipient,
        ephemeral: Data,
        aad: Data,
        contentKey: Data
    ) throws -> TMRecipientWrap {
        guard KeyID.epoch(publicKey: rcp.publicKey) == rcp.epochKeyID else {
            throw IdentityError.badRecipientsOrRandoms
        }
        let sealed = try HPKESender.seal(
            to: P256.KeyAgreement.PublicKey(x963Representation: rcp.publicKey),
            ephemeral: P256.KeyAgreement.PrivateKey(rawRepresentation: ephemeral),
            info: HeaderBinding.wrapInfo(scope: scope, epochKeyID: rcp.epochKeyID.bytes),
            aad: aad,
            plaintext: contentKey)
        var w = TMRecipientWrap()
        w.epochKeyID = rcp.epochKeyID.bytes
        w.enc = sealed.enc
        w.wrappedKey = sealed.ciphertext
        return w
    }
}
