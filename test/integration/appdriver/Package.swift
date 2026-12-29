// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "appdriver",
    platforms: [.macOS(.v14)],
    dependencies: [
        // The in-repo client; it brings thalmesh-messaging at the revision the root Package.swift pins.
        .package(name: "thalmesh", path: "../../.."),
    ],
    targets: [
        .executableTarget(
            name: "appdriver",
            dependencies: [
                .product(name: "ThalmeshClient", package: "thalmesh"),
                .product(name: "ThalmeshIdentity", package: "thalmesh"),
            ]
        )
    ],
    swiftLanguageModes: [.v5]
)
