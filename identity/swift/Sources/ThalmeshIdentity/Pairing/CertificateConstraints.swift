import Foundation

/// Reads whether an X.509 certificate is a CA the way Go's parser decides it: a version 3 certificate in strict
/// DER, an EC key on a named curve, no extension repeated, and basicConstraints with cA TRUE. iOS has no API for
/// certificate extensions and Security takes looser encodings, so this walks the DER itself; the certificate was
/// parsed by Security first. The cases all languages share are in identity/testdata/hubca.
enum CertificateConstraints {
    /// The content of OID 2.5.29.19, basicConstraints.
    private static let basicConstraintsOID = Data([0x55, 0x1d, 0x13])
    /// The content of OID 1.2.840.10045.2.1, id-ecPublicKey.
    private static let ecPublicKeyOID = Data([0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01])
    /// The curves Go knows, by the content of their OID, with the size of an uncompressed point.
    private static let pointSizes: [Data: Int] = [
        Data([0x2b, 0x81, 0x04, 0x00, 0x21]): 57,  // P-224
        Data([0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07]): 65,  // P-256
        Data([0x2b, 0x81, 0x04, 0x00, 0x22]): 97,  // P-384
        Data([0x2b, 0x81, 0x04, 0x00, 0x23]): 133,  // P-521
    ]

    static func isCA(_ der: Data) -> Bool {
        guard DERReader.isStrict(der), let certificate = CertificateFields(der), keyIsUsable(certificate.publicKeyInfo)
        else {
            return false
        }
        var seen = Set<Data>()
        var isCA = false
        for ext in certificate.extensions {
            guard ext.tag == 0x30, let parts = DERReader.children(of: ext.value), (2...3).contains(parts.count),
                  parts[0].tag == 0x06, seen.insert(parts[0].value).inserted
            else {
                return false
            }
            if parts[0].value == basicConstraintsOID {
                isCA = basicConstraintsSayCA(parts[parts.count - 1])
            }
        }
        return isCA
    }

    /// The extnValue OCTET STRING holds BasicConstraints ::= SEQUENCE { cA BOOLEAN DEFAULT FALSE,
    /// pathLenConstraint INTEGER (0..MAX) OPTIONAL }.
    private static func basicConstraintsSayCA(_ value: DERReader.Element) -> Bool {
        guard value.tag == 0x04, DERReader.isStrict(value.value),
              let inner = DERReader.children(of: value.value), inner.count == 1, inner[0].tag == 0x30,
              let fields = DERReader.children(of: inner[0].value), (1...2).contains(fields.count)
        else {
            return false
        }
        if fields.count == 2 {
            guard fields[1].tag == 0x02, let sign = fields[1].value.first, sign < 0x80 else {
                return false
            }
        }
        return fields[0].tag == 0x01 && fields[0].value == Data([0xff])
    }

    /// An EC key names its curve and has an uncompressed point of that curve's size. Other keys are left to Security.
    private static func keyIsUsable(_ info: [DERReader.Element]) -> Bool {
        guard info.count == 2, info[0].tag == 0x30, info[1].tag == 0x03,
              let algorithm = DERReader.children(of: info[0].value), let oid = algorithm.first, oid.tag == 0x06
        else {
            return false
        }
        guard oid.value == ecPublicKeyOID else {
            return true
        }
        guard algorithm.count == 2, algorithm[1].tag == 0x06, let size = pointSizes[algorithm[1].value] else {
            return false
        }
        // The BIT STRING starts with its count of unused bits, the point with 04 for uncompressed.
        return info[1].value.count == size + 1 && info[1].value.starts(with: [0x00, 0x04])
    }
}
