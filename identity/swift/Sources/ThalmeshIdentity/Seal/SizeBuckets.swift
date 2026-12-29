import Foundation
import ThalmeshMessaging
import SwiftProtobuf

/// The size buckets of the padded SignedBody and the padding itself.
public enum SizeBuckets {
    /// Each bucket with its exact plaintext length.
    public static let all: [(bucket: TMSizeBucket, size: Int)] = [
        (.sizeBucket1K, 1024),
        (.sizeBucket4K, 4096),
        (.sizeBucket16K, 16384),
        (.sizeBucket64K, 65536),
    ]

    /// The exact plaintext length of `bucket`, or 0 if unknown.
    public static func size(of bucket: TMSizeBucket) -> Int {
        all.first { $0.bucket == bucket }?.size ?? 0
    }

    /// Serializes `sb` (body, then signature, in field order) and appends
    /// zero padding (field 3: tag 0x1a, varint length, zeros) so the result is
    /// exactly the size of the smallest bucket that can be reached. Padding
    /// is n >= 1 zero bytes and costs 1 + len(varint(n)) + n; gaps no n can
    /// hit (1, 2, 130, ...) take the next bucket (contracts 1.6).
    public static func pad(_ sb: TMSignedBody) throws -> (padded: Data, bucket: TMSizeBucket) {
        var core = TMSignedBody()
        core.body = sb.body
        core.signature = sb.signature
        let bytes = try core.serializedData()
        for entry in all {
            if let out = padTo(bytes, size: entry.size) {
                return (out, entry.bucket)
            }
        }
        throw IdentityError.tooLarge
    }

    private static func padTo(_ core: Data, size: Int) -> Data? {
        if core.count == size {
            return core
        }
        for varintLength in 1...3 {
            let p = size - core.count - 1 - varintLength
            guard p >= 1, varintSize(p) == varintLength else {
                continue
            }
            var out = core
            out.append(0x1a)
            appendVarint(&out, p)
            out.append(Data(count: p))
            return out
        }
        return nil
    }

    private static func varintSize(_ v: Int) -> Int {
        var n = 1
        var rest = v >> 7
        while rest > 0 {
            n += 1
            rest >>= 7
        }
        return n
    }

    private static func appendVarint(_ out: inout Data, _ value: Int) {
        var v = value
        while v >= 0x80 {
            out.append(UInt8(v & 0x7f) | 0x80)
            v >>= 7
        }
        out.append(UInt8(v))
    }
}
