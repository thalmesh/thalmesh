import Foundation
import ThalmeshMessaging

/// The canonical byte forms that bind an envelope's header (contracts 1.6).
public enum HeaderBinding {
    /// The signature context of a Body.
    public static let bodyContext = "thalmesh.v1.SignedBody"

    /// `"thalmesh.v1.Header" || 0x00 || u32be(schema_major) || u8(len(scope)) ||
    /// scope || envelope_id(16) || u8(size_bucket) || u8(once) ||
    /// i64be(expires_at_unix_ms)`.
    public static func aad(_ h: TMRoutingHeader) throws -> Data {
        // A known bucket keeps its enum value inside the one byte of the AAD
        // (257 would otherwise read as 1); a scope token is at most 32 bytes.
        let scope = Data(h.scope.utf8)
        guard RosterFields.isScope(h.scope), h.envelopeID.count == 16, SizeBuckets.size(of: h.sizeBucket) != 0 else {
            throw IdentityError.badScopeOrEnvelopeID
        }
        var out = Data("thalmesh.v1.Header".utf8)
        out.append(0)
        out.append(bigEndian: UInt64(h.schemaMajor), bytes: 4)
        out.append(UInt8(scope.count))
        out.append(scope)
        out.append(h.envelopeID)
        out.append(UInt8(truncatingIfNeeded: h.sizeBucket.rawValue))
        out.append(h.once ? 1 : 0)
        out.append(bigEndian: UInt64(bitPattern: h.expiresAtUnixMs), bytes: 8)
        return out
    }

    /// The HPKE info of one wrap:
    /// `"thalmesh.v1.wrap" || 0x00 || scope || 0x00 || epoch_key_id`.
    public static func wrapInfo(scope: String, epochKeyID: Data) -> Data {
        var out = Data("thalmesh.v1.wrap".utf8)
        out.append(0)
        out.append(Data(scope.utf8))
        out.append(0)
        out.append(epochKeyID)
        return out
    }

    /// Rounds a Body expiry up to a whole minute, as the header carries it;
    /// 0 stays 0. A negative expiry, or one so large that rounding up would
    /// overflow, has no header form: nil, and a receiver treats it as a
    /// header mismatch (rule 6).
    public static func headerExpiry(bodyExpiresAtUnixMs ms: Int64) -> Int64? {
        let minute: Int64 = 60_000
        guard ms != 0 else {
            return 0
        }
        guard ms > 0, ms <= Int64.max - (minute - 1) else {
            return nil
        }
        return (ms + (minute - 1)) / minute * minute
    }
}

extension Data {
    fileprivate mutating func append(bigEndian value: UInt64, bytes count: Int) {
        for shift in stride(from: (count - 1) * 8, through: 0, by: -8) {
            append(UInt8(truncatingIfNeeded: value >> UInt64(shift)))
        }
    }
}
