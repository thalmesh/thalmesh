// swift-tools-version:6.0
import PackageDescription

// The Swift libraries of this repository, for apps and for CI: the identity library and the client.
let package = Package(
    name: "Thalmesh",
    // CryptoKit's HPKE (used to open wraps) needs macOS 14 / iOS 17.
    platforms: [.macOS(.v14), .iOS(.v17)],
    products: [
        .library(name: "ThalmeshIdentity", targets: ["ThalmeshIdentity"]),
        .library(name: "ThalmeshClient", targets: ["ThalmeshClient"]),
    ],
    dependencies: [
        // By URL, not by the submodule's path: SwiftPM refuses a local dependency inside a package that an app
        // requires by revision or version. The revision is the submodule's commit; scripts/check-swift-messaging-pin.sh
        // (in the CI changes job) fails when the two differ. Keep this call on one line: the script reads it.
        .package(url: "https://github.com/thalmesh/thalmesh-messaging.git", revision: "a70709dad781e88941a14be8b700e6faef84f85c"),
        .package(url: "https://github.com/apple/swift-protobuf.git", from: "1.44.0"),
        // Held to the minor the transport was verified against (WebSocket, NKEY, JetStream pull). An app that
        // depends on this package can still resolve a patch release; the exact versions are in Package.resolved.
        .package(url: "https://github.com/nats-io/nats.swift.git", .upToNextMinor(from: "0.5.0")),
        // NKEY generation in tests; the minor nats.swift resolves to.
        .package(url: "https://github.com/nats-io/nkeys.swift.git", .upToNextMinor(from: "0.2.0")),
    ],
    targets: [
        .target(
            name: "ThalmeshIdentity",
            dependencies: [
                .product(name: "ThalmeshMessaging", package: "thalmesh-messaging"),
                .product(name: "SwiftProtobuf", package: "swift-protobuf"),
            ],
            path: "identity/swift/Sources/ThalmeshIdentity"),
        .target(
            name: "ThalmeshClient",
            dependencies: [
                "ThalmeshIdentity",
                .product(name: "Nats", package: "nats.swift"),
                .product(name: "JetStream", package: "nats.swift"),
                .product(name: "ThalmeshMessaging", package: "thalmesh-messaging"),
            ],
            path: "client/swift/Sources/ThalmeshClient",
            // nats.swift 0.5.0 is not Sendable-clean.
            swiftSettings: [.swiftLanguageMode(.v5)]),
        .testTarget(
            name: "ThalmeshIdentityTests",
            dependencies: ["ThalmeshIdentity"],
            path: "identity/swift/Tests/ThalmeshIdentityTests"),
        .testTarget(
            name: "ThalmeshClientTests",
            dependencies: [
                "ThalmeshClient",
                "ThalmeshIdentity",
                .product(name: "NKeys", package: "nkeys.swift"),
                .product(name: "Nats", package: "nats.swift"),
                .product(name: "JetStream", package: "nats.swift"),
                .product(name: "ThalmeshMessaging", package: "thalmesh-messaging"),
            ],
            path: "client/swift/Tests/ThalmeshClientTests",
            swiftSettings: [.swiftLanguageMode(.v5)]),
    ]
)
