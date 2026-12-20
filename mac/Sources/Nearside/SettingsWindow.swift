import NearsideCore
import SwiftUI

/// Settings in a window of its own (as on Windows): more room than the panel, and it stays open
/// while you look at the phone or another app.
@MainActor
final class SettingsWindowController: NSObject, NSWindowDelegate {
    private let engine: SyncEngine
    private var window: NSWindow?
    /// Set by the menu-bar controller: setup, moving between the setups.
    var openSetup: () -> Void = {}
    var getMoreFeatures: () -> Void = {}
    var pairSimple: () -> Void = {}

    init(engine: SyncEngine) {
        self.engine = engine
    }

    func show() {
        let window = window ?? makeWindow()
        self.window = window
        window.makeKeyAndOrderFront(nil)
        DockPresence.opened("settings")
    }

    func close() { window?.close() }

    func windowWillClose(_ notification: Notification) {
        DockPresence.closed("settings")
    }

    private func makeWindow() -> NSWindow {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 700, height: 720),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "\(Flavor.appName) Settings"
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 640, height: 420)
        window.contentView = NSHostingView(rootView: SettingsView(
            engine: engine,
            onDone: { [weak self] in self?.close() },
            openSetup: { [weak self] in self?.close(); self?.openSetup() },
            getMoreFeatures: { [weak self] in self?.close(); self?.getMoreFeatures() },
            pairSimple: { [weak self] in self?.close(); self?.pairSimple() }
        ).tint(Theme.accent))
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("Settings")
        // A size saved by an older, narrower Settings would wrap the tabs: never below this.
        if window.frame.width < 640 || window.frame.height < 560 {
            window.setContentSize(NSSize(width: max(700, window.contentLayoutRect.width), height: max(720, window.contentLayoutRect.height)))
            window.center()
        }
        return window
    }
}
