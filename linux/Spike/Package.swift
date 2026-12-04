// swift-tools-version: 6.0
import PackageDescription

// Test tool for Linux (not shipped): core/'s adb transport (sockets, mDNS, USB) in a console,
// before the app. As windows/Spike's nearside-spike.
let package = Package(
    name: "NearsideLinuxSpike",
    dependencies: [.package(path: "../../core")],
    targets: [
        // Finds, pairs and runs adb commands with the adb client alone.
        .executableTarget(name: "nearside-spike", dependencies: [.product(name: "NativeAdb", package: "core")]),
    ]
)
