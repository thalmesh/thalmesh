import Foundation

/// The parts of a version 3 X.509 certificate that the hub CA check needs. Reading them applies the rules Go's
/// parser has for the frame around them: one certificate and nothing after it, a serial that is not negative and
/// the same signature algorithm inside and outside.
struct CertificateFields {
    /// The children of subjectPublicKeyInfo.
    let publicKeyInfo: [DERReader.Element]
    /// The Extension elements; empty when the certificate has none.
    let extensions: [DERReader.Element]

    /// Nil when `der` is not such a certificate.
    init?(_ der: Data) {
        guard let top = DERReader.children(of: der), top.count == 1, top[0].tag == 0x30,
              let outer = DERReader.children(of: top[0].value), outer.count == 3,
              outer[0].tag == 0x30, outer[1].tag == 0x30, outer[2].tag == 0x03,
              // version, serial, signature, issuer, validity, subject, subjectPublicKeyInfo, then the optional ones
              let fields = DERReader.children(of: outer[0].value), fields.count >= 7,
              fields[0].tag == 0xa0, fields[0].value == Data([0x02, 0x01, 0x02]),
              fields[1].tag == 0x02, let sign = fields[1].value.first, sign < 0x80,
              fields[2...6].allSatisfy({ $0.tag == 0x30 }), fields[2].value == outer[1].value,
              let keyInfo = DERReader.children(of: fields[6].value)
        else {
            return nil
        }
        publicKeyInfo = keyInfo
        guard let explicit = fields[7...].first(where: { $0.tag == 0xa3 }) else {
            extensions = []
            return
        }
        guard let list = DERReader.children(of: explicit.value), list.count == 1, list[0].tag == 0x30,
              let found = DERReader.children(of: list[0].value)
        else {
            return nil
        }
        extensions = found
    }
}
