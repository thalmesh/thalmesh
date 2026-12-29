import Foundation
import Security

/// The check of the hub CA a signed JoinBundle carries (contracts 1.7 step 6): PEM made only of CERTIFICATE
/// blocks, each a version 3 certificate whose one basicConstraints extension says CA, with nothing but whitespace
/// around and between them and no headers. The CA becomes a trust anchor for the scope's hubs, so anything else is
/// refused. The text rules follow Go's `encoding/pem`, so the Go, C# and Swift sides accept the same bytes: lines
/// end at "\n", trailing spaces, tabs and "\r" are ignored, markers start their line, and spaces and tabs inside
/// the base64 are ignored.
public enum HubCAPem {
    private static let begin = "-----BEGIN CERTIFICATE-----"
    private static let end = "-----END CERTIFICATE-----"

    /// Throws `HubCARefused` unless `pem` passes. Returns the DER of each certificate, in order.
    @discardableResult
    public static func check(_ pem: Data) throws -> [Data] {
        guard String(data: pem, encoding: .utf8) != nil else {
            throw HubCARefused(reason: "not UTF-8 text")
        }
        var certificates: [Data] = []
        var body: String?
        // Split the bytes: as Swift Characters, "\r\n" is one character and never equals "\n".
        for raw in pem.split(separator: 0x0a, omittingEmptySubsequences: false) {
            let line = trimEnd(raw)
            if let open = body {
                if line == end {
                    certificates.append(try certificate(base64: open, index: certificates.count + 1))
                    body = nil
                } else if line.hasPrefix("-----") || line.contains(":") {
                    throw HubCARefused(reason: "block \(certificates.count + 1) has headers or a stray marker")
                } else {
                    body = open + line.unicodeScalars.filter { $0 != " " && $0 != "\t" && $0 != "\r" }
                        .map(String.init).joined()
                }
            } else if line == begin {
                body = ""
            } else if !line.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                throw HubCARefused(reason: "unexpected text outside a CERTIFICATE block")
            }
        }
        guard body == nil, !certificates.isEmpty else {
            throw HubCARefused(reason: body == nil ? "no CERTIFICATE block" : "a block has no END line")
        }
        return certificates
    }

    /// The certificates as plain PEM: 64-character base64 lines and "\n" line ends, the layout every PEM reader
    /// takes. Write this, not the bytes the bundle carried, as the scope's CA file.
    public static func pem(_ certificates: [Data]) -> Data {
        var text = ""
        for der in certificates {
            text += begin + "\n"
            let base64 = der.base64EncodedString(options: [.lineLength64Characters, .endLineWithLineFeed])
            text += base64 + "\n" + end + "\n"
        }
        return Data(text.utf8)
    }

    /// One line without its trailing spaces, tabs and "\r", as Go's PEM reader reads it.
    private static func trimEnd(_ line: Data.SubSequence) -> String {
        var out = line
        while let last = out.last, last == 0x20 || last == 0x09 || last == 0x0d {
            out = out.dropLast()
        }
        return String(decoding: out, as: UTF8.self)
    }

    private static func certificate(base64: String, index: Int) throws -> Data {
        guard let der = Data(base64Encoded: base64),
              SecCertificateCreateWithData(nil, der as CFData) != nil
        else {
            throw HubCARefused(reason: "block \(index) is not a certificate")
        }
        guard CertificateConstraints.isCA(der) else {
            throw HubCARefused(reason: "block \(index) is not a CA certificate")
        }
        return der
    }
}
