// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "appdriver",
    platforms: [.macOS(.v14)],
    dependencies: [
        .package(path: "../../../.tools/thalmesh-client"), // the app client export (scripts/integration.sh)
        .package(
            url: "https://github.com/thalmesh/thalmesh-messaging.git",
            revision: "55041e24f2c6206b9accb1e662d9c0445f01108c"
        ),
    ],
    targets: [
        .executableTarget(
            name: "appdriver",
            dependencies: [
                .product(name: "ThalmeshClient", package: "thalmesh-client"),
                .product(name: "ThalmeshMessaging", package: "thalmesh-messaging"),
            ]
        )
    ],
    swiftLanguageModes: [.v5]
)
