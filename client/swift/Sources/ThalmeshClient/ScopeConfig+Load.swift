import Foundation

extension ScopeConfig {
    /// Builds the configuration of a paired scope from its scope file.
    ///
    /// The hubs are the hubs' `app_websocket_urls` in file order. The root certificate is `rootCertificate` when
    /// given; otherwise the file's `ca_file`, resolved against the scope file's folder (an absolute path is kept),
    /// which must exist. The NKEY seed is not in the file, so the caller passes the `credential`.
    ///
    /// - Throws: `invalidScopeFile` for a missing, malformed or unusable file, `caFileMissing` when the named CA
    ///   file is not there.
    public static func load(
        scopeFile: URL,
        credential: NatsCredential,
        rootCertificate: URL? = nil
    ) throws -> ScopeConfig {
        let file = try ScopeFile.read(from: scopeFile)
        return ScopeConfig(
            scope: file.scope,
            mailbox: file.mailbox,
            hubs: HubList(urls: try hubURLs(of: file)),
            credential: credential,
            rootCertificate: try rootCertificate ?? caFile(of: file, beside: scopeFile))
    }

    private static func hubURLs(of file: ScopeFile) throws -> [URL] {
        try (file.hubs ?? []).flatMap { $0.appWebsocketURLs ?? [] }.map { text in
            guard let url = URL(string: text) else {
                throw ThalmeshClientError.invalidScopeFile("hub URL \(text) is not a URL")
            }
            return url
        }
    }

    private static func caFile(of file: ScopeFile, beside scopeFile: URL) throws -> URL? {
        guard let name = file.caFile, !name.isEmpty else {
            return nil
        }
        let url = name.hasPrefix("/")
            ? URL(fileURLWithPath: name)
            : scopeFile.deletingLastPathComponent().appendingPathComponent(name)
        guard FileManager.default.fileExists(atPath: url.path) else {
            throw ThalmeshClientError.caFileMissing(url)
        }
        return url
    }
}
