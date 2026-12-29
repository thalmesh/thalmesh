import Foundation
import XCTest

@testable import ThalmeshClient

/// The transport against a real nats-server: pulling, acking, publishing, access control.
final class NatsMailboxTransportTests: TransportTestCase {
    func testPullAckAndResumeWithDurableConsumer() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let first = try transport(config(hubs: [hub.url], user: user))
        try await first.connect()
        for number in 1...3 {
            _ = try await first.publish(subject: ownSubject, payload: Data([UInt8(number)]), msgID: "m\(number)")
        }

        let mails = try await first.fetch()
        XCTAssertEqual(mails.map { $0.payload }, [Data([1]), Data([2]), Data([3])])
        XCTAssertEqual(mails.map { $0.delivered }, [1, 1, 1])
        XCTAssertEqual(mails.map { $0.subject }, [String](repeating: ownSubject, count: 3))
        XCTAssertEqual(mails.map { $0.streamSequence }, [1, 2, 3])
        try await mails[0].ack()
        try await mails[1].ack()
        try await first.flush()
        await first.close()

        // The third message is still unacked: a new link gets nothing until ack_wait runs out.
        let second = try transport(config(hubs: [hub.url], user: user))
        try await second.connect()
        let again = try await second.fetch()
        XCTAssertEqual(again.count, 0)
    }

    func testMsgIdDedupIsReported() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        let transport = try transport(config(hubs: [hub.url], user: user))
        try await transport.connect()

        let first = try await transport.publish(subject: ownSubject, payload: Data([9]), msgID: "same")
        let second = try await transport.publish(subject: ownSubject, payload: Data([9]), msgID: "same")
        XCTAssertFalse(first)
        XCTAssertTrue(second)
        let mails = try await transport.fetch()
        XCTAssertEqual(mails.count, 1)
    }

    func testUnknownNkeyIsRefusedAndTheCauseIsShown() async throws {
        let known = try HubUser.make()
        let stranger = try HubUser.make()
        let hub = try await startedHub(users: [known])
        let transport = try transport(config(hubs: [hub.url], user: stranger))

        do {
            try await transport.connect()
            XCTFail("a stranger connected")
        } catch ThalmeshClientError.noHubReachable(let scope, let cause) {
            XCTAssertEqual(scope, "scope-a")
            XCTAssertNotNil(cause)
        }
        let hubURL = await transport.connectedHub
        XCTAssertNil(hubURL)
    }

    func testMissingConsumerIsAnErrorWhenCreationIsOff() async throws {
        let user = try HubUser.make()
        let hub = try await startedHub(users: [user])
        var settings = config(hubs: [hub.url], user: user)
        settings.createConsumerIfMissing = false
        let strict = try transport(settings)

        do {
            try await strict.connect()
            XCTFail("connected without a consumer")
        } catch ThalmeshClientError.noHubReachable(_, let cause) {
            XCTAssertTrue(cause?.contains("mb-\(testMailbox)") ?? false, "cause: \(cause ?? "nil")")
        }

        settings.createConsumerIfMissing = true
        let creating = try transport(settings)
        try await creating.connect()
        try await strict.connect()
        let hubURL = await strict.connectedHub
        XCTAssertEqual(hubURL, hub.url)
    }

    func testWorksUnderTheHubsPerDevicePermissions() async throws {
        let device = try HubUser.make(mailbox: testMailbox)
        let admin = try HubUser.make()
        let hub = try await startedHub(users: [device, admin])
        // The hub (admin) creates the consumer; the device may only read it and pull.
        let setup = try transport(config(hubs: [hub.url], user: admin))
        try await setup.connect()
        var settings = config(hubs: [hub.url], user: device)
        settings.createConsumerIfMissing = false
        let restricted = try transport(settings)
        try await restricted.connect()

        _ = try await restricted.publish(subject: ownSubject, payload: Data([7]), msgID: "p1")
        let mails = try await restricted.fetch()
        XCTAssertEqual(mails.map { $0.payload }, [Data([7])])
        try await mails[0].ack()
        try await restricted.flush()
        let none = try await restricted.fetch()
        XCTAssertEqual(none.count, 0)
    }
}
