import Foundation
import XCTest

/// Throwaway certificates for the TLS tests, made with the system's `openssl`.
enum TestCertificates {
    /// A CA and a server certificate (for 127.0.0.1 and localhost) that it signed.
    struct Server {
        let caFile: URL
        let certFile: URL
        let keyFile: URL
    }

    private static let openssl = URL(fileURLWithPath: "/usr/bin/openssl")

    /// Makes a new CA and server certificate in a fresh temporary directory, removed when the test ends.
    /// Skips the test when `openssl` is not there, unless THALMESH_REQUIRE_NATS=1 (then it fails).
    static func make(for test: XCTestCase) throws -> Server {
        guard FileManager.default.isExecutableFile(atPath: openssl.path) else {
            if ProcessInfo.processInfo.environment["THALMESH_REQUIRE_NATS"] == "1" {
                XCTFail("openssl is missing at /usr/bin/openssl; the TLS tests need it")
            }
            throw XCTSkip("openssl is not at /usr/bin/openssl; the TLS tests need it to make certificates")
        }
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("thalmesh-certs-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        test.addTeardownBlock { try? FileManager.default.removeItem(at: directory) }

        let file = { directory.appendingPathComponent($0) }
        try write(file("ext.cnf"), """
            basicConstraints = CA:FALSE
            subjectAltName = IP:127.0.0.1, DNS:localhost
            """)
        try write(file("ca.cnf"), """
            [req]
            distinguished_name = dn
            x509_extensions = ext
            prompt = no
            [dn]
            CN = thalmesh-test-ca
            [ext]
            basicConstraints = critical, CA:TRUE
            keyUsage = critical, keyCertSign, cRLSign
            """)
        try run(["ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", file("ca.key").path])
        try run(["req", "-x509", "-new", "-key", file("ca.key").path, "-sha256", "-days", "2",
                 "-config", file("ca.cnf").path, "-out", file("ca.pem").path])
        try run(["ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", file("server.key").path])
        try run(["req", "-new", "-key", file("server.key").path, "-subj", "/CN=localhost",
                 "-out", file("server.csr").path])
        try run(["x509", "-req", "-in", file("server.csr").path, "-CA", file("ca.pem").path,
                 "-CAkey", file("ca.key").path, "-CAcreateserial", "-sha256", "-days", "2",
                 "-extfile", file("ext.cnf").path, "-out", file("server.pem").path])
        return Server(caFile: file("ca.pem"), certFile: file("server.pem"), keyFile: file("server.key"))
    }

    private static func write(_ url: URL, _ text: String) throws {
        try text.write(to: url, atomically: true, encoding: .utf8)
    }

    private static func run(_ arguments: [String]) throws {
        let process = Process()
        process.executableURL = openssl
        process.arguments = arguments
        let output = Pipe()
        process.standardOutput = output
        process.standardError = output
        try process.run()
        let text = String(data: output.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
        process.waitUntilExit()
        if process.terminationStatus != 0 {
            throw NSError(
                domain: "TestCertificates", code: Int(process.terminationStatus),
                userInfo: [NSLocalizedDescriptionKey: "openssl \(arguments.first ?? "") failed: \(text)"])
        }
    }
}
