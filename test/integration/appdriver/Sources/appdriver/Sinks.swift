import Foundation
import ThalmeshClient
import ThalmeshMessaging

/// Appends one JSON line per delivered Body to the file named by IT_OUT
/// (stderr when unset) and counts them.
actor OutputSink: DeliverySink, AckSink {
    private(set) var delivered = 0
    private let path: String?

    init(path: String?) {
        self.path = path
    }

    func deliver(_ delivery: Delivery) async {
        delivered += 1
        var text = ""
        if delivery.body.kind == TMKinds.assistantNote,
            let note = try? TMAppAssistantNote(serializedBytes: delivery.body.payload)
        {
            text = note.text
        }
        let line: [String: String] = [
            "node": delivery.body.node,
            "envelope_id": delivery.body.envelopeID.map { String(format: "%02x", $0) }.joined(),
            "kind": delivery.body.kind,
            "text": text,
        ]
        guard let data = try? JSONSerialization.data(withJSONObject: line, options: [.sortedKeys]) else {
            return
        }
        append(data + Data("\n".utf8))
    }

    /// The app sends nothing in this driver, so acks from others are only noted.
    func acked(_ envelopeIDs: [Data], by node: String, scope: String) {
        log("ack from \(node) for \(envelopeIDs.count) envelope(s)")
    }

    private func append(_ data: Data) {
        guard let path else {
            FileHandle.standardError.write(data)
            return
        }
        if !FileManager.default.fileExists(atPath: path) {
            FileManager.default.createFile(atPath: path, contents: nil)
        }
        guard let handle = FileHandle(forWritingAtPath: path) else {
            log("cannot open \(path)")
            return
        }
        handle.seekToEndOfFile()
        handle.write(data)
        try? handle.close()
    }
}

func log(_ message: String) {
    FileHandle.standardError.write(Data("appdriver: \(message)\n".utf8))
}
