import XCTest

@testable import ThalmeshClient

/// A damaged file is moved aside and replaced; a healthy or newer one is left alone; the folder is prepared.
final class SQLiteInboxStoreRecoveryTests: XCTestCase {
    func testACorruptFileIsMovedAsideAndAFreshStoreOpens() async throws {
        let directory = try makeTempDirectory()
        let url = directory.appendingPathComponent("inbox.sqlite")
        let garbage = Data(repeating: 0x5A, count: 5000)
        try garbage.write(to: url)
        let store = try SQLiteInboxStore.openRecovering(url: url, clock: { Date(timeIntervalSince1970: 1_700_000_000) })
        XCTAssertEqual(store.recoveredFrom?.lastPathComponent, "inbox.sqlite.corrupt-1700000000000")
        XCTAssertEqual(try Data(contentsOf: XCTUnwrap(store.recoveredFrom)), garbage, "the bad file is kept as it was")
        let filed = try await store.file(sqliteTestEntry("a", seq: 1))
        XCTAssertTrue(filed)
    }

    func testADamagedPageIsRecoveredToo() async throws {
        let url = try makeTempDirectory().appendingPathComponent("inbox.sqlite")
        do {
            let store = try SQLiteInboxStore(url: url)
            for index in 0..<200 {
                _ = try await store.file(sqliteTestEntry("k\(index)", seq: UInt64(index)))
            }
            await store.close()
        }
        var bytes = try Data(contentsOf: url)
        XCTAssertGreaterThan(bytes.count, 8192)
        bytes.replaceSubrange(4096..<8192, with: Data(repeating: 0xFF, count: 4096))
        try bytes.write(to: url)
        let store = try SQLiteInboxStore.openRecovering(url: url)
        XCTAssertNotNil(store.recoveredFrom)
        let known = try await store.contains("k1")
        XCTAssertFalse(known, "the fresh store starts empty")
    }

    func testAHealthyFileIsNotRecovered() async throws {
        let url = try makeTempDirectory().appendingPathComponent("inbox.sqlite")
        let first = try SQLiteInboxStore(url: url)
        _ = try await first.file(sqliteTestEntry("a", seq: 1))
        await first.close()
        let store = try SQLiteInboxStore.openRecovering(url: url)
        XCTAssertNil(store.recoveredFrom)
        let known = try await store.contains("a")
        XCTAssertTrue(known)
    }

    func testAStoreNewerThanTheAppIsRefusedNotMovedAside() throws {
        let directory = try makeTempDirectory()
        let url = directory.appendingPathComponent("inbox.sqlite")
        try SQLiteDatabase(path: url.path).execute("PRAGMA user_version = 99")
        XCTAssertThrowsError(try SQLiteInboxStore.openRecovering(url: url)) {
            XCTAssertEqual(($0 as? SQLiteError)?.code, -1)
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directory.path).filter { $0.contains("corrupt") }, [])
    }

    func testTheLocationCreatesAnExcludedFolderAndOpensTheStore() async throws {
        let directory = try makeTempDirectory().appendingPathComponent("Thalmesh")
        let store = try InboxStoreLocation.open(directory: directory)
        let filed = try await store.file(sqliteTestEntry("a", seq: 1))
        XCTAssertTrue(filed)
        XCTAssertTrue(FileManager.default.fileExists(atPath: directory.appendingPathComponent("inbox.sqlite").path))
        XCTAssertEqual(try directory.resourceValues(forKeys: [.isExcludedFromBackupKey]).isExcludedFromBackup, true)
    }
}
