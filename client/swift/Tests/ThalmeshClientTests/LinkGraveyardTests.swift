import XCTest

@testable import ThalmeshClient

final class LinkGraveyardTests: XCTestCase {
    func testItKeepsAtMostItsLimit() {
        let graveyard = LinkGraveyard(limit: 3)
        for _ in 0..<10 {
            graveyard.keep(NSObject())
        }
        XCTAssertEqual(graveyard.count, 3)
    }

    func testItKeepsTheNewestAndLetsGoOfTheOldest() {
        weak var oldest: NSObject?
        weak var newest: NSObject?
        let graveyard = LinkGraveyard(limit: 2)
        autoreleasepool {
            let first = NSObject()
            oldest = first
            graveyard.keep(first)
            graveyard.keep(NSObject())
            let last = NSObject()
            newest = last
            graveyard.keep(last)
        }
        XCTAssertNil(oldest)
        XCTAssertNotNil(newest)
    }
}
