import Foundation
import ThalmeshMessaging

/// The approver side of one pairing.
public struct Approval: Sendable {
    /// C, as the device showed it.
    public let commitment: Data
    /// The challenge to send: a fresh nonce, the scope's root key id and the
    /// key id of the approving admin.
    public let challenge: TMJoinChallenge

    /// A request that does not open the commitment.
    public struct RevealRefused: Error, Equatable {}

    /// Stores C and builds the challenge from a fresh nonce and the key id of
    /// the scope root the device will be enrolled under and of the admin that
    /// will sign the bundle.
    public static func begin(commitment: Data, root: KeyID, admin: KeyID) throws -> Approval {
        guard commitment.count == 32 else {
            throw IdentityError.badRequest
        }
        var ch = TMJoinChallenge()
        ch.approverNonce = Data((0..<PairingCode.nonceLength).map { _ in UInt8.random(in: 0...255) })
        ch.rootKeyID = root.bytes
        ch.adminKeyID = admin.bytes
        return Approval(commitment: Data(commitment), challenge: ch)
    }

    /// Resumes an approval whose challenge was already made.
    public init(commitment: Data, challenge: TMJoinChallenge) {
        self.commitment = commitment
        self.challenge = challenge
    }

    /// Refuses `r` unless it opens the commitment, parses it and returns it
    /// with the code to show. Nothing is signed before the human confirms.
    public func finish(reveal r: Data) throws -> (request: TMJoinRequest, sas: String) {
        guard PairingCode.commitment(request: r) == commitment else {
            throw RevealRefused()
        }
        let q = try TMJoinRequest(serializedBytes: r)
        try PairingCode.checkRequest(q)
        return (q, PairingCode.sas(request: r, challenge: challenge))
    }
}
