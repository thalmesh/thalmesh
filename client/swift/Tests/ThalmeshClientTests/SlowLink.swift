import Foundation
import Network

/// A TCP relay in front of a hub that can hold every byte back, each way, as a weak mobile link does.
final class SlowLink: @unchecked Sendable {
    private let queue = DispatchQueue(label: "slow-link")
    private let listener: NWListener
    private let target: NWEndpoint.Port
    private var delay: TimeInterval = 0
    private var connections: [NWConnection] = []

    init(to port: Int) throws {
        target = NWEndpoint.Port(integerLiteral: UInt16(port))
        // Loopback only: listening on every interface can raise the firewall's question on a Mac.
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        listener = try NWListener(using: parameters)
    }

    /// Starts listening and returns the URL that leads to the hub through this relay.
    func start() async throws -> URL {
        listener.newConnectionHandler = { [weak self] in self?.relay($0) }
        let port: UInt16 = await withCheckedContinuation { ready in
            listener.stateUpdateHandler = { [listener] state in
                if case .ready = state {
                    listener.stateUpdateHandler = nil
                    ready.resume(returning: listener.port?.rawValue ?? 0)
                }
            }
            listener.start(queue: queue)
        }
        guard let url = URL(string: "ws://127.0.0.1:\(port)") else {
            throw URLError(.badURL)
        }
        return url
    }

    /// From now on, each way takes `seconds`.
    func slow(by seconds: TimeInterval) {
        queue.sync { delay = seconds }
    }

    func stop() {
        queue.sync {
            listener.cancel()
            connections.forEach { $0.cancel() }
            connections = []
        }
    }

    private func relay(_ client: NWConnection) {
        let hub = NWConnection(host: "127.0.0.1", port: target, using: .tcp)
        connections += [client, hub]
        client.start(queue: queue)
        hub.start(queue: queue)
        pump(from: client, to: hub)
        pump(from: hub, to: client)
    }

    private func pump(from source: NWConnection, to sink: NWConnection) {
        source.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { [weak self] data, _, isComplete, error in
            guard let self else {
                return
            }
            let done = isComplete || error != nil
            // The same pause for every chunk on one serial queue keeps their order.
            queue.asyncAfter(deadline: .now() + delay) {
                if let data, !data.isEmpty {
                    sink.send(content: data, completion: .contentProcessed { _ in })
                }
                if done {
                    sink.cancel()
                }
            }
            if !done {
                pump(from: source, to: sink)
            }
        }
    }
}
