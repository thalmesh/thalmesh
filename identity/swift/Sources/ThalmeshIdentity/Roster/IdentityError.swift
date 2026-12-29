import Foundation

/// Errors of the identity library that are not receiver rules.
public enum IdentityError: Error, Equatable {
    case badRecordType
    case badRequest
    case badChallenge
    case badScopeOrEnvelopeID
    case tooLarge
    case badRecipientsOrRandoms
    case lease
    case signatureForm
    case sender
    case secondChallenge
    case noEpochKey
    case random
}
