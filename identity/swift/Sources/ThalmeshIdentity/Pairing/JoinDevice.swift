import Foundation
import ThalmeshMessaging

/// The device side of one pairing, kept between its steps by the caller.
public struct Join: Sendable {
    /// The request.
    public let request: TMJoinRequest
    /// R, exactly as revealed.
    public let raw: Data
    /// C, shown first.
    public let commitment: Data
    /// The one challenge this R answered, kept by `reveal` and to be stored
    /// by the caller; `complete` accepts only a bundle signed by its admin
    /// under its root.
    public private(set) var challenge: TMJoinChallenge?

    /// Builds a Join for a request that already has its device nonce
    /// (resuming a pending join, and the test vectors). Pass the stored
    /// `challenge` when resuming one that was already answered, so that a
    /// second challenge is refused after a restart too.
    public init(request: TMJoinRequest, challenge: TMJoinChallenge? = nil) throws {
        try PairingCode.checkRequest(request)
        if let challenge {
            try PairingCode.checkChallenge(challenge)
        }
        self.request = request
        self.raw = try request.serializedData()
        self.commitment = PairingCode.commitment(request: raw)
        self.challenge = challenge
    }

    /// Builds R with a fresh device nonce and its commitment. The identity
    /// key, NATS user and mailbox are made by the caller beforehand.
    public static func new(request: TMJoinRequest) throws -> Join {
        var req = request
        req.deviceNonce = Data((0..<PairingCode.nonceLength).map { _ in UInt8.random(in: 0...255) })
        return try Join(request: req)
    }

    /// Takes the approver's challenge and returns R and the code to show. It
    /// accepts the first challenge and the same one again (a resumed pending
    /// join), and refuses any other: a device that answered several could be
    /// made to show the code of a relay's root.
    public mutating func reveal(challenge ch: TMJoinChallenge) throws -> (request: Data, sas: String) {
        try PairingCode.checkChallenge(ch)
        if let challenge, challenge != ch {
            throw IdentityError.secondChallenge
        }
        challenge = ch
        return (raw, PairingCode.sas(request: raw, challenge: ch))
    }
}
