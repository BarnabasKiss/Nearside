import AppKit
import NearsideCore

/// Downloaded with Safari, the zip is unzipped in Downloads and Nearside is opened from there.
/// At first launch from outside Applications it offers to move itself there (where it's easy to
/// find and can update itself), then opens again from there. Never for Nearside Dev, which runs
/// from the build folder.
enum MoveToApplications {
    private static let declinedKey = "MoveToApplications.declined"

    /// True when Nearside is moving: it quits, and the copy in Applications opens.
    @MainActor
    static func offerIfNeeded() -> Bool {
        let defaults = UserDefaults.standard
        guard !Flavor.isDev, !defaults.bool(forKey: declinedKey) else { return false }
        let running = Bundle.main.bundleURL
        // Opened straight from the download, macOS runs a read-only copy somewhere hidden
        // ("translocation"): the app to move is the one in Downloads.
        let translocated = running.path.contains("/AppTranslocation/")
        guard let source = translocated ? originalURL(of: running) : running,
              !isInApplications(source) else { return false }

        let alert = NSAlert()
        alert.messageText = "Move Nearside to Applications?"
        alert.informativeText = "Nearside is running from \(source.deletingLastPathComponent().lastPathComponent). In Applications it's easy to find, and it can update itself."
        alert.addButton(withTitle: "Move to Applications")
        alert.addButton(withTitle: "Not Now")
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = "Don't ask again"
        NSApp.activate()
        let answer = alert.runModal()
        if alert.suppressionButton?.state == .on { defaults.set(true, forKey: declinedKey) }
        guard answer == .alertFirstButtonReturn else { return false }

        let destination = URL(fileURLWithPath: "/Applications").appendingPathComponent(source.lastPathComponent)
        let files = FileManager.default
        do {
            // An older Nearside there goes to the Trash (it can be put back from there).
            if files.fileExists(atPath: destination.path) { try files.trashItem(at: destination, resultingItemURL: nil) }
            // Copied, then the download trashed: a translocated copy may be running from it.
            try files.copyItem(at: source, to: destination)
            try? files.trashItem(at: source, resultingItemURL: nil)
        } catch {
            let failed = NSAlert()
            failed.messageText = "Nearside couldn't move itself"
            failed.informativeText = "\(error.localizedDescription) Drag Nearside to the Applications folder in the Finder instead."
            failed.runModal()
            NSWorkspace.shared.activateFileViewerSelecting([source])
            return false
        }
        reopen(destination)
        return true
    }

    private static func isInApplications(_ url: URL) -> Bool {
        let path = url.resolvingSymlinksInPath().path
        let home = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Applications").path
        return path.hasPrefix("/Applications/") || path.hasPrefix(home + "/")
    }

    /// Where a translocated app really is (Security's SecTranslocateCreateOriginalPathForURL,
    /// which has no header); nil if that can't be found.
    private static func originalURL(of url: URL) -> URL? {
        guard let security = dlopen("/System/Library/Frameworks/Security.framework/Security", RTLD_LAZY),
              let symbol = dlsym(security, "SecTranslocateCreateOriginalPathForURL") else { return nil }
        typealias Original = @convention(c) (CFURL, UnsafeMutablePointer<Unmanaged<CFError>?>?) -> Unmanaged<CFURL>?
        let original = unsafeBitCast(symbol, to: Original.self)
        return original(url as CFURL, nil)?.takeRetainedValue() as URL?
    }

    /// Opens the moved app once this one has quit (two copies would both want the phone).
    @MainActor
    private static func reopen(_ app: URL) {
        let pid = ProcessInfo.processInfo.processIdentifier
        let waiter = Process()
        waiter.executableURL = URL(fileURLWithPath: "/bin/sh")
        // The path goes in as $0, so no quoting is needed.
        waiter.arguments = ["-c", "while /bin/kill -0 \(pid) 2>/dev/null; do /bin/sleep 0.2; done; /usr/bin/open \"$0\"", app.path]
        try? waiter.run()
        NSApp.terminate(nil)
    }
}
