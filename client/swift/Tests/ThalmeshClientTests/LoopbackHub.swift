import Darwin
import Foundation
import JetStream
import NKeys
import Nats
import ThalmeshMessaging
import XCTest

/// An NKEY user of a test hub.
struct HubUser {
    let seed: String
    let publicKey: String
    /// A `permissions { ... }` body for the server config; nil allows everything.
    let permissions: String?

    /// A fresh user. With `mailbox` it gets the per-device permissions of a real hub: publish to mailboxes and
    /// the own consumer's pull and ack subjects, subscribe only under the own inbox prefix.
    static func make(mailbox: String? = nil, scope: String = "scope-a") throws -> HubUser {
        let pair = try KeyPair(keyPairType: .user)
        guard let mailbox else {
            return HubUser(seed: try pair.seed, publicKey: try pair.publicKeyEncoded, permissions: nil)
        }
        let consumer = "mb-\(mailbox)"
        let permissions = """
            publish = ["\(scope).node.*.in", "$JS.API.CONSUMER.INFO.MAIL.\(consumer)", \
            "$JS.API.CONSUMER.MSG.NEXT.MAIL.\(consumer)", "$JS.ACK.MAIL.\(consumer).>"]
            subscribe = ["_INBOX_\(mailbox).>"]
            """
        return HubUser(seed: try pair.seed, publicKey: try pair.publicKeyEncoded, permissions: permissions)
    }
}

/// A real nats-server on 127.0.0.1: WebSocket (with TLS when given a certificate, else without), NKEY users and
/// JetStream with a `MAIL` stream.
final class LoopbackHub {
    let port: Int
    private let monitorPort: Int
    private let directory: URL
    private let binary: URL
    private let users: [HubUser]
    private let admin: HubUser
    private let tls: TestCertificates.Server?
    private var process: Process?

    /// Where `scripts/fetch-nats-server.sh` puts the binary.
    static var binaryURL: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent(".tools/nats-server")
    }

    /// The server binary; skips the test when it is missing, unless THALMESH_REQUIRE_NATS=1 (then it fails).
    static func requireBinary() throws -> URL {
        let binary = binaryURL
        if FileManager.default.isExecutableFile(atPath: binary.path) {
            return binary
        }
        if ProcessInfo.processInfo.environment["THALMESH_REQUIRE_NATS"] == "1" {
            XCTFail("nats-server is missing; run client/swift/scripts/fetch-nats-server.sh")
        }
        throw XCTSkip("nats-server is not installed (client/swift/scripts/fetch-nats-server.sh)")
    }

    /// Prepares a hub (not started). The ports are fixed from here on, so a stopped hub can come back.
    /// With `tls` the hub serves wss, and its own admin client trusts `tls.caFile`.
    init(users: [HubUser], tls: TestCertificates.Server? = nil) throws {
        self.tls = tls
        binary = try Self.requireBinary()
        port = try Self.freePort()
        monitorPort = try Self.freePort()
        self.users = users
        admin = try HubUser.make()
        directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("thalmesh-hub-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    /// The URL apps use for this hub.
    var url: URL {
        URL(string: "\(tls == nil ? "ws" : "wss")://127.0.0.1:\(port)")!
    }

    /// Starts the server and makes sure the `MAIL` stream exists.
    func start() async throws {
        let config = directory.appendingPathComponent("hub.conf")
        try configText().write(to: config, atomically: true, encoding: .utf8)
        let server = Process()
        server.executableURL = binary
        server.arguments = ["-c", config.path]
        server.standardOutput = FileHandle.nullDevice
        server.standardError = FileHandle.nullDevice
        try server.run()
        process = server
        try await waitForPort()
        try await ensureStream()
    }

    /// Stops the server. Safe to call twice.
    func stop() {
        guard let server = process else {
            return
        }
        process = nil
        kill(server.processIdentifier, SIGCONT)
        server.terminate()
        server.waitUntilExit()
    }

    /// Freezes the server: connections are accepted by the kernel and never answered, as with a sleeping hub.
    func pause() {
        if let server = process {
            kill(server.processIdentifier, SIGSTOP)
        }
    }

    /// Thaws a paused server.
    func resume() {
        if let server = process {
            kill(server.processIdentifier, SIGCONT)
        }
    }

    /// Number of open client connections, from the server's monitoring port.
    func connectionCount() async throws -> Int {
        let url = URL(string: "http://127.0.0.1:\(monitorPort)/connz")!
        let (data, _) = try await URLSession.shared.data(from: url)
        let json = try JSONSerialization.jsonObject(with: data) as? [String: Any]
        return json?["num_connections"] as? Int ?? -1
    }

    private func configText() -> String {
        let entries = (users + [admin]).map { user -> String in
            let permissions = user.permissions.map { ", permissions: { \($0) }" } ?? ""
            return "{ nkey: \"\(user.publicKey)\"\(permissions) }"
        }
        return """
            listen: 127.0.0.1:-1
            http: 127.0.0.1:\(monitorPort)
            jetstream { store_dir: "\(directory.path)/js" }
            websocket { host: "127.0.0.1", port: \(port), \(websocketTLS) }
            authorization { users = [ \(entries.joined(separator: ", ")) ] }
            """
    }

    private var websocketTLS: String {
        guard let tls else {
            return "no_tls: true"
        }
        return "tls { cert_file: \"\(tls.certFile.path)\", key_file: \"\(tls.keyFile.path)\" }"
    }

    private func waitForPort() async throws {
        for _ in 0..<100 {
            if Self.accepts(port: port) {
                return
            }
            try await Task.sleep(nanoseconds: 100_000_000)
        }
        throw NSError(domain: "LoopbackHub", code: 1, userInfo: [NSLocalizedDescriptionKey: "nats-server did not open port \(port)"])
    }

    /// JetStream may need a moment after the port is open.
    private func ensureStream() async throws {
        let options = NatsClientOptions().url(url).nkey(admin.seed)
        if let tls {
            _ = options.rootCertificates(tls.caFile)
        }
        let client = options.build()
        try await client.connect()
        let jetStream = JetStreamContext(client: client)
        let config = StreamConfig(name: TMSubjects.streamMail, subjects: ["scope-a.node.*.in"])
        var failure: Error?
        for _ in 0..<50 {
            do {
                if try await jetStream.getStream(name: config.name) == nil {
                    _ = try await jetStream.createStream(cfg: config)
                }
                failure = nil
                break
            } catch {
                failure = error
                try await Task.sleep(nanoseconds: 100_000_000)
            }
        }
        try await client.close()
        if let failure {
            throw failure
        }
    }

    private static func accepts(port: Int) -> Bool {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        defer { close(fd) }
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = in_port_t(port).bigEndian
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        let result = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                connect(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        return result == 0
    }

    /// A port nobody listens on right now.
    static func freePort() throws -> Int {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        defer { close(fd) }
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        let bound = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, length) }
        }
        let named = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(fd, $0, &length) }
        }
        guard bound == 0, named == 0 else {
            throw NSError(domain: "LoopbackHub", code: 2, userInfo: [NSLocalizedDescriptionKey: "no free port"])
        }
        return Int(UInt16(bigEndian: address.sin_port))
    }
}
