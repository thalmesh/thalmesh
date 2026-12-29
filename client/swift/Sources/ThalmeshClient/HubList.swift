import Foundation

/// The hubs of a scope in order of preference: the first is the one to use when it answers.
public struct HubList: Sendable, Equatable {
    /// WebSocket URLs, most preferred first.
    public var urls: [URL]

    /// Creates a list; the order is kept.
    public init(urls: [URL]) {
        self.urls = urls
    }

    /// The most preferred hub, if any.
    public var preferred: URL? {
        urls.first
    }

    /// True when no hub is listed.
    public var isEmpty: Bool {
        urls.isEmpty
    }

    /// Position of `url` in the list (0 is the most preferred), or nil when it is not listed.
    public func rank(of url: URL) -> Int? {
        urls.firstIndex(of: url)
    }

    /// The hubs preferred over `url`, most preferred first. Empty for the preferred hub; the whole list when
    /// `url` is not listed.
    public func better(than url: URL) -> [URL] {
        guard let rank = rank(of: url) else {
            return urls
        }
        return Array(urls[..<rank])
    }

    /// Throws `invalidConfig` for a URL that is not `ws://` or `wss://`.
    public func validate() throws {
        for url in urls where url.scheme != "ws" && url.scheme != "wss" {
            throw ThalmeshClientError.invalidConfig("hub \(url.absoluteString) is not ws:// or wss://")
        }
    }
}
