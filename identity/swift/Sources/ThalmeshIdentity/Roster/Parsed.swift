import Foundation
import SwiftProtobuf
import ThalmeshMessaging

/// One input record after decoding (rule R1).
struct Parsed<M> {
    let index: Int
    let sr: TMSignedRecord
    let signer: KeyID
    let msg: M
}
