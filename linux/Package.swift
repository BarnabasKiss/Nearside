// swift-tools-version: 6.0
import PackageDescription

// The Linux app's Swift side: the engine (core/) with this computer's platform, as a shared
// library the C# app loads (libNearsideBridge.so, the same C API as the Windows DLL).
// Sources/NearsideBridge is a symlink to windows/Sources/NearsideBridge, so the bridge is upstream's,
// unchanged; Sources/WindowsPlatform is the Linux platform under the module name the bridge imports.
let package = Package(
    name: "linux",
    products: [
        .library(name: "NearsideBridge", type: .dynamic, targets: ["NearsideBridge"]),
    ],
    dependencies: [.package(path: "../core")],
    targets: [
        // <sys/xattr.h>, which Swift's Glibc module doesn't include.
        .systemLibrary(name: "CLinux"),
        // The clipboard, screenshots, downloads, network changes; hooks for notifications and video.
        .target(name: "WindowsPlatform", dependencies: [.product(name: "NearsideCore", package: "core"), "CLinux"]),
        .target(name: "NearsideBridge", dependencies: [.product(name: "NearsideCore", package: "core"), "WindowsPlatform"]),
    ]
)
