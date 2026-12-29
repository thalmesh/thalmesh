import Foundation

/// Reads whether an X.509 certificate is a CA the way Go's parser decides it: a version 3 certificate, no
/// extension repeated, and its basicConstraints with cA TRUE. iOS has no API for certificate extensions, so this
/// walks the DER of tbsCertificate itself; the certificate was parsed by Security first.
enum CertificateConstraints {
    /// The DER of OID 2.5.29.19, basicConstraints.
    private static let basicConstraintsOID = Data([0x55, 0x1d, 0x13])

    static func isCA(_ der: Data) -> Bool {
        guard let extensions = extensions(of: der) else {
            return false
        }
        var seen = Set<Data>()
        var isCA = false
        for ext in extensions {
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

    /// The extnValue OCTET STRING holds BasicConstraints ::= SEQUENCE { cA BOOLEAN DEFAULT FALSE, ... }.
    private static func basicConstraintsSayCA(_ value: DERReader.Element) -> Bool {
        guard value.tag == 0x04, let inner = DERReader.children(of: value.value), inner.count == 1,
              inner[0].tag == 0x30, let fields = DERReader.children(of: inner[0].value)
        else {
            return false
        }
        return fields.first.map { $0.tag == 0x01 && $0.value == Data([0xff]) } ?? false
    }

    /// The Extension elements of a version 3 certificate: Certificate → tbsCertificate → [3] → SEQUENCE OF.
    private static func extensions(of der: Data) -> [DERReader.Element]? {
        guard let top = DERReader.children(of: der), top.count == 1, top[0].tag == 0x30,
              let tbs = DERReader.children(of: top[0].value)?.first, tbs.tag == 0x30,
              let fields = DERReader.children(of: tbs.value),
              let version = fields.first, version.tag == 0xa0,
              let number = DERReader.children(of: version.value), number.count == 1,
              number[0].tag == 0x02, number[0].value == Data([0x02]),
              let explicit = fields.first(where: { $0.tag == 0xa3 }),
              let list = DERReader.children(of: explicit.value), list.count == 1, list[0].tag == 0x30
        else {
            return nil
        }
        return DERReader.children(of: list[0].value)
    }
}
