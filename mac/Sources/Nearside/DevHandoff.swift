import AppKit
import NearsideCore

/// Nearside and Nearside Dev (a development build, see Flavor) never run together: both would
/// want the phone, the shortcuts and the menu bar. Opening one quits the other, and quitting
/// Nearside Dev opens Nearside again, so trying a build is: open it, then quit it.
@MainActor
enum DevHandoff {
    private static let releasedID = "dev.nearside.mac"
    private static let devID = "dev.nearside.mac.dev"

    /// At launch, before the engine starts: asks the other build to quit and waits (up to five
    /// seconds) until it has, so its shortcuts and phone connection are free.
    static func takeOver() {
        let others = NSRunningApplication.runningApplications(withBundleIdentifier: Flavor.isDev ? releasedID : devID)
        guard !others.isEmpty else { return }
        others.forEach { $0.terminate() }
        let deadline = Date().addingTimeInterval(5)
        while others.contains(where: { !$0.isTerminated }), Date() < deadline {
            RunLoop.current.run(until: Date().addingTimeInterval(0.1))
        }
    }

    /// Nearside Dev quitting: opens Nearside again, in the background. Through `open`, which
    /// outlives us. When Nearside is what asked us to quit, this finds it running already.
    static func handBack() {
        guard Flavor.isDev else { return }
        let installed = "/Applications/Nearside.app"
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/open")
        process.arguments = FileManager.default.fileExists(atPath: installed) ? ["-g", installed] : ["-g", "-b", releasedID]
        try? process.run()
    }
}
