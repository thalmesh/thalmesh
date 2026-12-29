import Foundation
import Nats
import XCTest

@testable import ThalmeshClient

/// Request/reply over the transport against a real nats-server (hub service API, contracts 3.3).
final class NatsRequestTests: TransportTestCase {
    private let getSubject = "scope-a.hub.roster.get"

    /// A second client on the hub that answers `subject` with `reply`, or keeps quiet when `reply` is nil.
    private func responder(hub: LoopbackHub, user: HubUser, subject: String, reply: Data?) async throws -> NatsClient {
        let client = NatsClientOptions().url(hub.url).nkey(user.seed).build()
        try await client.connect()
        let subscription = try await client.subscribe(subject: subject)
        Task {
            for try await message in subscription {
                if let reply, let to = message.replySubject {
                    try await client.publish(reply, subject: to)
                }
            }
        }
        try await client.flush()
        addTeardownBlock { try? await client.close() }
        return client
    }

    func testRequestReturnsTheReply() async throws {
        let device = try HubUser.make()
        let service = try HubUser.make()
        let hub = try await startedHub(users: [device, service])
        _ = try await responder(hub: hub, user: service, subject: getSubject, reply: Data([4, 2]))
        let transport = try transport(config(hubs: [hub.url], user: device))
        try await transport.connect()
        let reply = try await transport.request(subject: getSubject, payload: Data([1]), timeout: 5)
        XCTAssertEqual(reply, Data([4, 2]))
    }

    func testNobodyServingTheSubjectThrowsNoRespondersAndKeepsTheLink() async throws {
        let device = try HubUser.make()
        let hub = try await startedHub(users: [device])
        let transport = try transport(config(hubs: [hub.url], user: device))
        try await transport.connect()
        do {
            _ = try await transport.request(subject: getSubject, payload: Data(), timeout: 5)
            XCTFail("expected noResponders")
        } catch ThalmeshClientError.noResponders(let subject) {
            XCTAssertEqual(subject, getSubject)
        }
        _ = try await transport.publish(subject: ownSubject, payload: Data([1]), msgID: "after")
    }

    func testARefusedSubjectFailsTheRequestAndKeepsTheLink() async throws {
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
        do {
            _ = try await restricted.request(subject: "scope-a.hub.admin.secret", payload: Data(), timeout: 0.5)
            XCTFail("expected a refusal")
        } catch ThalmeshClientError.requestTimedOut(let subject) {
            // The hub reports a refused publish only asynchronously, so the request runs out of time.
            XCTAssertEqual(subject, "scope-a.hub.admin.secret")
        }
        _ = try await restricted.publish(subject: ownSubject, payload: Data([1]), msgID: "after")
    }

    func testCancellingARequestKeepsTheLink() async throws {
        let device = try HubUser.make()
        let service = try HubUser.make()
        let hub = try await startedHub(users: [device, service])
        _ = try await responder(hub: hub, user: service, subject: getSubject, reply: nil)
        let transport = try transport(config(hubs: [hub.url], user: device))
        try await transport.connect()
        let task = Task { try await transport.request(subject: getSubject, payload: Data(), timeout: 5) }
        try await Task.sleep(nanoseconds: 100_000_000)
        task.cancel()
        do {
            _ = try await task.value
            XCTFail("expected CancellationError")
        } catch is CancellationError {
        }
        _ = try await transport.publish(subject: ownSubject, payload: Data([1]), msgID: "after")
    }

    func testASilentServiceTimesOutAndKeepsTheLink() async throws {
        let device = try HubUser.make()
        let service = try HubUser.make()
        let hub = try await startedHub(users: [device, service])
        _ = try await responder(hub: hub, user: service, subject: getSubject, reply: nil)
        let transport = try transport(config(hubs: [hub.url], user: device))
        try await transport.connect()
        do {
            _ = try await transport.request(subject: getSubject, payload: Data(), timeout: 0.3)
            XCTFail("expected requestTimedOut")
        } catch ThalmeshClientError.requestTimedOut(let subject) {
            XCTAssertEqual(subject, getSubject)
        }
        _ = try await transport.publish(subject: ownSubject, payload: Data([1]), msgID: "after")
    }
}
