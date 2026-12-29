import Foundation
import XCTest

@testable import ThalmeshClient

final class HubListTests: XCTestCase {
    private let one = URL(string: "wss://one")!
    private let two = URL(string: "wss://two")!
    private let three = URL(string: "wss://three")!

    func testPreferredAndRank() {
        let list = HubList(urls: [one, two, three])
        XCTAssertEqual(list.preferred, one)
        XCTAssertFalse(list.isEmpty)
        XCTAssertEqual(list.rank(of: one), 0)
        XCTAssertEqual(list.rank(of: three), 2)
        XCTAssertNil(list.rank(of: URL(string: "wss://other")!))
        XCTAssertTrue(HubList(urls: []).isEmpty)
        XCTAssertNil(HubList(urls: []).preferred)
    }

    func testBetterThanListsMorePreferredHubsInOrder() {
        let list = HubList(urls: [one, two, three])
        XCTAssertEqual(list.better(than: three), [one, two])
        XCTAssertEqual(list.better(than: two), [one])
        XCTAssertEqual(list.better(than: one), [])
        XCTAssertEqual(list.better(than: URL(string: "wss://other")!), [one, two, three])
    }

    func testOnlyWebSocketSchemesPass() throws {
        try HubList(urls: [one, URL(string: "ws://plain")!]).validate()
        XCTAssertThrowsError(try HubList(urls: [one, URL(string: "nats://x")!]).validate()) { error in
            XCTAssertEqual(error as? ThalmeshClientError, .invalidConfig("hub nats://x is not ws:// or wss://"))
        }
    }
}
