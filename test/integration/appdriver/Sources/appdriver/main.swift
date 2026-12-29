import Foundation

func parseArguments() throws -> (config: String, count: Int, timeout: TimeInterval) {
    var values: [String: String] = [:]
    var args = CommandLine.arguments.dropFirst()
    while let flag = args.popFirst() {
        guard flag.hasPrefix("--"), let value = args.popFirst() else {
            throw DriverError.usage("appdriver --config <app.json> --count <N> --timeout <seconds>")
        }
        values[flag] = value
    }
    guard let config = values["--config"], let count = values["--count"].flatMap(Int.init),
        let timeout = values["--timeout"].flatMap(TimeInterval.init)
    else {
        throw DriverError.usage("appdriver --config <app.json> --count <N> --timeout <seconds>")
    }
    return (config, count, timeout)
}

do {
    let arguments = try parseArguments()
    let config = try DriverConfig.load(path: arguments.config)
    let sink = OutputSink(path: ProcessInfo.processInfo.environment["IT_OUT"])
    let driver = try Driver(config: config, count: arguments.count, timeout: arguments.timeout, sink: sink)
    exit(await driver.run())
} catch {
    log("\(error)")
    exit(2)
}
