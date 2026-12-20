import NearsideCore
import NearsideMac
import AppKit
import Carbon
@preconcurrency import CoreSpotlight
import CryptoKit
import UniformTypeIdentifiers

/// Owns the phone-app windows. While any is open Nearside is a regular app (Dock icon, ⌘-Tab,
/// menus), as phone apps should feel like Mac apps; with none it goes back to the menu bar.
/// Also the ways in: the launcher (⌥⌘P), the Dock menu and Spotlight, all behind the AuthGate.
@MainActor
final class PhoneWindowManager {
    /// For window-level actions ("Reopen") that need to open a new window.
    private(set) static weak var shared: PhoneWindowManager?

    private let engine: SyncEngine
    let library: PhoneAppLibrary
    private(set) var windows: [AppWindowController] = []
    /// The phone window (one at most).
    private(set) var phoneWindow: PhoneWindowController?
    private var openingPhone = false
    private(set) lazy var launcher = PhoneLauncher(library: library, engine: engine) { [weak self] app in self?.open(app) }
    private let auth = AuthGate.shared
    private var hotKey: HotKey?
    private var opening: Set<String> = []

    /// "Open on Phone" on `package`'s window: a phone call in it talks on the phone again.
    func callMovedToPhone(package: String) {
        if engine.calls.ongoing?.package == package { engine.calls.moveAudio(toMac: false) }
    }

    /// A call in an app that has a window here shows in that window, not in the pinned call card.
    private func callWindowsChanged() {
        engine.calls.windowPackages = Set(windows.map(\.app.package))
    }

    init(engine: SyncEngine) {
        self.engine = engine
        library = PhoneAppLibrary(engine: engine)
        Self.shared = self
        library.onChange = { [weak self] _ in self?.indexApps() }
        indexApps() // the saved list: launchers and Spotlight are there before the phone answers
        // The phone gone a while: its apps leave Spotlight and Applications until it's back.
        engine.onPhoneAway = { [weak self] away in
            if away {
                self?.launcher.hide()
                PhoneSpotlight.remove()
                PhoneAppLaunchers.removeAll()
                NSLog("Nearside: phone away; its apps removed from Spotlight and Applications")
            } else {
                self?.indexApps()
            }
        }
        launcher.isLocked = { [weak self] in self?.auth.isLocked ?? true }
        auth.onLock = { [weak self] in
            self?.windows.forEach { $0.setLocked(true) }
            self?.phoneWindow?.setLocked(true)
        }
        registerLauncherShortcut()
        // Ready before the first ⌥⌘P (building it then is what made the first open slow).
        DispatchQueue.main.asyncAfter(deadline: .now() + 3) { [weak self] in
            self?.launcher.prepare()
            if self?.engine.state == .connected { self?.library.refresh() }
        }
        NotificationCenter.default.addObserver(forName: LauncherShortcut.changed, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.registerLauncherShortcut() }
        }
    }

    /// The launcher's shortcut from anywhere (⌥⌘P unless changed in Settings), and in the menu.
    private func registerLauncherShortcut() {
        let shortcut = LauncherShortcut.current
        hotKey?.unregister()
        hotKey = HotKey(keyCode: shortcut.keyCode, modifiers: shortcut.carbonModifiers) { [weak self] in self?.toggleLauncher() }
        let item = NSApp.mainMenu?.items.lazy.compactMap(\.submenu).flatMap(\.items)
            .first { $0.action == #selector(AppDelegate.showPhoneLauncher(_:)) }
        item?.keyEquivalent = shortcut.key
        item?.keyEquivalentModifierMask = shortcut.modifiers
    }

    /// The keyboard-layout setting changed: every window tells the phone again.
    static let keyboardLayoutSettingChanged = Notification.Name("PhoneKeyboardLayoutSettingChanged")

    /// The launcher only while the phone is connected (the shortcut does nothing otherwise, as on
    /// Windows); hiding it always works.
    func toggleLauncher() {
        if launcher.isShown { launcher.hide() } else { showLauncher() }
    }

    func showLauncher() {
        guard engine.state == .connected, available() else { return }
        launcher.show()
    }

    /// Phone-app windows need Wireless debugging: in the simple setup, every way in says so.
    private func available() -> Bool {
        if engine.isAvailable(.phoneApps) { return true }
        LockedPrompt.show("Phone apps in windows")
        return false
    }

    func open(_ app: PhoneApp) {
        guard available() else { return }
        // One window per app: a second open brings the existing one forward.
        if let existing = windows.first(where: { $0.app.package == app.package }) {
            Task { if await auth.authenticate(opening: false) { unlockWindows(); existing.show() } }
            return
        }
        guard !opening.contains(app.package) else { return }
        opening.insert(app.package)
        Task { [weak self] in
            guard let self else { return }
            defer { opening.remove(app.package) }
            await phoneShapeKnown() // before the check: nothing may lock the Mac between it and the window
            guard await auth.authenticate(opening: true) else { return }
            unlockWindows()
            guard let renderer = MetalRenderer(),
                  let controller = AppWindowController(app: app, engine: engine, renderer: renderer, icon: library.icons[app.id],
                                                       onClosed: { [weak self] in self?.closed($0) }) else { return }
            library.markUsed(app)
            windows.append(controller)
            callWindowsChanged()
            updateActivationPolicy()
            controller.show()
        }
    }

    /// Files dropped on a window that its app couldn't take (the phone window just beeps).
    func shareFailed(package: String, accepts: Bool) {
        if let window = windows.first(where: { $0.app.package == package }) { window.shareFailed(accepts: accepts) } else { NSSound.beep() }
    }

    /// A phone notification's "Open on Mac": in its app's window (opening one if needed), where
    /// the notification opens as tapping it on the phone would.
    func openNotification(key: String, package: String, label: String) {
        guard available() else { return }
        if let existing = windows.first(where: { $0.app.package == package }) {
            Task {
                guard await auth.authenticate(opening: false) else { return }
                unlockWindows()
                existing.openNotification(key)
                existing.show()
            }
            return
        }
        guard !opening.contains(package) else { return }
        opening.insert(package)
        let app = library.app(package: package) ?? PhoneApp(package: package, activity: "", label: label.isEmpty ? package : label)
        Task { [weak self] in
            guard let self else { return }
            defer { opening.remove(package) }
            await phoneShapeKnown()
            guard await auth.authenticate(opening: true) else { return }
            unlockWindows()
            guard let renderer = MetalRenderer(),
                  let controller = AppWindowController(app: app, engine: engine, renderer: renderer, icon: library.icons[app.id],
                                                       notification: key, onClosed: { [weak self] in self?.closed($0) }) else { return }
            library.markUsed(app)
            windows.append(controller)
            callWindowsChanged()
            updateActivationPolicy()
            controller.show()
        }
    }

    /// The phone window: a phone of its own, with our home screen (one at most).
    func openPhoneWindow() {
        if let phoneWindow {
            Task { if await auth.authenticate(opening: false) { unlockWindows(); phoneWindow.show() } }
            return
        }
        guard !openingPhone else { return }
        openingPhone = true
        Task { [weak self] in
            guard let self else { return }
            defer { openingPhone = false }
            await phoneShapeKnown() // before the check: nothing may lock the Mac between it and the window
            guard await auth.authenticate(opening: true) else { return }
            unlockWindows()
            makePhoneWindow()
        }
    }

    /// Windows use the phone's density and shape: ask the phone if it hasn't told us since launch
    /// (an app started at another density keeps the wrong text size, even back on the phone).
    private func phoneShapeKnown() async {
        guard !PhoneInfo.isCurrent else { return }
        _ = await engine.phoneApps() // the reply carries them (~150 ms)
    }

    private func makePhoneWindow() {
        guard let renderer = MetalRenderer(),
              let controller = PhoneWindowController(engine: engine, library: library, renderer: renderer,
                                                     onClosed: { [weak self] _ in self?.phoneWindowClosed() }) else { return }
        phoneWindow = controller
        updateActivationPolicy()
        controller.show()
    }

    private func phoneWindowClosed() {
        phoneWindow = nil
        DispatchQueue.main.async { [weak self] in self?.updateActivationPolicy() }
    }

    func focusedPhoneWindow() {
        NSApp.applicationIconImage = nil // Nearside's own icon: the phone window is "the phone"
        dockIconApp = nil
    }

    /// From Spotlight: the app's `pkg/activity`.
    /// Spotlight's entries and the launchers, from the app list as it is (a setting changed, or
    /// the list did).
    func indexApps() {
        guard !engine.phoneAway else { return }
        PhoneSpotlight.index(library.apps, hasIcon: { [library] in library.hasIcon($0) }, icon: { [library] in library.iconPNG($0) })
        PhoneAppLaunchers.sync(library.apps, hasIcon: { [library] in library.hasIcon($0) }, icon: { [library] in library.iconPNG($0) })
    }

    /// From a launcher: only an app the phone has (a link can't open anything else). Just after
    /// launch the list may still be loading: then once more when it's in.
    func open(package: String, retry: Bool = true) {
        guard available() else { return }
        if let app = library.app(package: package) { return open(app) }
        guard retry else { return NSLog("Nearside: no phone app \(package)") }
        library.refresh()
        DispatchQueue.main.asyncAfter(deadline: .now() + 4) { [weak self] in self?.open(package: package, retry: false) }
    }

    func open(id: String) {
        guard available() else { return }
        if let app = library.app(id: id) { return open(app) }
        let parts = id.split(separator: "/", maxSplits: 1).map(String.init)
        guard parts.count == 2 else { return }
        open(PhoneApp(package: parts[0], activity: parts[1], label: parts[0]))
    }

    /// A covered window's "Unlock" button.
    func unlock() {
        Task { if await auth.authenticate(opening: false) { unlockWindows() } }
    }

    private func unlockWindows() {
        windows.forEach { $0.setLocked(false) }
        phoneWindow?.setLocked(false)
    }

    /// The phone's "Stop" button: every window closes (its app is already back on the phone).
    func closeAll() {
        for controller in windows { controller.window.close() }
        phoneWindow?.window.close()
    }

    private func closed(_ controller: AppWindowController) {
        windows.removeAll { $0 === controller }
        callWindowsChanged()
        focusOrder.removeAll { $0 === controller }
        showDockIcon(for: windows.last)
        // Let the close finish before the Dock icon goes (switching policy mid-close drops focus).
        DispatchQueue.main.async { [weak self] in self?.updateActivationPolicy() }
    }

    private func updateActivationPolicy() {
        DockPresence.phoneWindowsOpen = !windows.isEmpty || phoneWindow != nil
        DockPresence.update()
    }

    /**
     * Makes Nearside the active app, so a phone app opens in front. Since macOS 14
     * `NSApp.activate()` only asks, and it's refused while another app is in front (the launcher
     * panel doesn't activate us, and Touch ID and the connection take a moment): the window
     * opened behind and needed a click on the Dock icon (user report). The older call still
     * brings us forward (verified on macOS 27 with Finder in front); if a later macOS ignores it
     * too, LaunchServices is asked to open us, as a Dock click does.
     */
    static func bringToFront() {
        NSApp.activate(ignoringOtherApps: true) // deprecated, but the only call that isn't just a request
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) {
            guard !NSApp.isActive else { return }
            let configuration = NSWorkspace.OpenConfiguration()
            configuration.activates = true
            NSWorkspace.shared.openApplication(at: Bundle.main.bundleURL, configuration: configuration)
        }
    }

    // MARK: - Dock icon

    /// The Dock (and ⌘-Tab) icon follows the phone app in front: all windows share Nearside's
    /// one Dock tile, so it shows that app's icon with a small Nearside badge.
    func focused(_ controller: AppWindowController) {
        showDockIcon(for: controller)
        focusOrder.removeAll { $0 === controller }
        focusOrder.append(controller)
    }

    /// Windows by when they were last in use, oldest first.
    private var focusOrder: [AppWindowController] = []

    func leastRecentlyUsed(except controller: AppWindowController) -> AppWindowController? {
        let order = windows.sorted { a, b in
            (focusOrder.firstIndex { $0 === a } ?? -1) < (focusOrder.firstIndex { $0 === b } ?? -1)
        }
        return order.first { $0 !== controller }
    }

    private var dockIconApp: String?

    private func showDockIcon(for controller: AppWindowController?) {
        guard let controller, let icon = library.icons[controller.app.id] else {
            if controller == nil, phoneWindow?.window.isKeyWindow != true || windows.isEmpty {
                NSApp.applicationIconImage = nil; dockIconApp = nil // Nearside's own
            }
            return
        }
        guard dockIconApp != controller.app.id else { return }
        dockIconApp = controller.app.id
        let image = Self.badged(icon)
        NSApp.applicationIconImage = image
        // Test hook: NEARSIDE_TEST_DOCK_ICON=<png> saves what the Dock shows.
        if let path = ProcessInfo.processInfo.environment["NEARSIDE_TEST_DOCK_ICON"],
           let tiff = image.tiffRepresentation, let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]) {
            try? png.write(to: URL(fileURLWithPath: path))
        }
    }

    private static let badge = Bundle.main.image(forResource: "AppIcon")

    private static func badged(_ icon: NSImage) -> NSImage {
        NSImage(size: NSSize(width: 512, height: 512), flipped: false) { rect in
            icon.draw(in: rect)
            if let badge {
                // Bottom right, like a shortcut's badge; the badge's own tile is inset 10 %.
                let side = rect.width * 0.42
                badge.draw(in: NSRect(x: rect.maxX - side * 0.98, y: rect.minY - side * 0.02, width: side, height: side))
            }
            return true
        }
    }

    /// The Dock icon's menu: the open phone apps, then "Open Phone App…".
    func dockMenu() -> NSMenu {
        let menu = NSMenu()
        for controller in windows {
            let item = NSMenuItem(title: controller.app.label, action: #selector(AppWindowController.bringForward(_:)), keyEquivalent: "")
            item.target = controller
            item.image = library.icons[controller.app.id].map(Self.menuIcon)
            menu.addItem(item)
        }
        if !windows.isEmpty { menu.addItem(.separator()) }
        let open = NSMenuItem(title: "Open Phone App…", action: #selector(AppDelegate.showPhoneLauncher(_:)), keyEquivalent: "")
        menu.addItem(open)
        menu.addItem(NSMenuItem(title: "Phone Window", action: #selector(AppDelegate.showPhoneWindow(_:)), keyEquivalent: ""))
        return menu
    }

    static func menuIcon(_ image: NSImage) -> NSImage {
        let small = image.copy() as! NSImage
        small.size = NSSize(width: 16, height: 16)
        return small
    }
}

/// Phone apps in the Mac's Spotlight: "Instagram, Phone app" opens it in a window here.
enum PhoneSpotlight {
    static let domain = "phone-apps"
    static let enabledKey = "PhoneApps.spotlight"

    static var enabled: Bool { UserDefaults.standard.object(forKey: enabledKey) as? Bool ?? true }

    @MainActor
    /// `hasIcon` is cheap (the signature); `icon` draws a PNG, so it's only asked when indexing.
    static func index(_ apps: [PhoneApp], hasIcon: (PhoneApp) -> Bool, icon: (PhoneApp) -> Data?) {
        let index = CSSearchableIndex.default()
        // With the launchers on, Spotlight lists those as apps: no second entry per app.
        guard enabled, !PhoneAppLaunchers.enabled else {
            UserDefaults.standard.removeObject(forKey: "PhoneApps.spotlightSignature")
            index.deleteSearchableItems(withDomainIdentifiers: [domain]) { _ in }
            return
        }
        // Re-index only when the list or its icons changed.
        let signature = apps.map { "\($0.id)|\($0.label)|\($0.version)|\(hasIcon($0))" }.joined(separator: "\n")
        let key = "PhoneApps.spotlightSignature"
        let hash = SHA256.hash(data: Data(signature.utf8)).map { String(format: "%02x", $0) }.joined()
        guard UserDefaults.standard.string(forKey: key) != hash else { return }
        let items = apps.map { app in
            let attributes = CSSearchableItemAttributeSet(contentType: .application)
            attributes.title = app.label
            attributes.displayName = app.label
            attributes.contentDescription = "Phone app. Opens in a window on this Mac."
            attributes.keywords = ["phone", "android", app.package]
            attributes.thumbnailData = icon(app)
            return CSSearchableItem(uniqueIdentifier: app.id, domainIdentifier: domain, attributeSet: attributes)
        }
        index.deleteSearchableItems(withDomainIdentifiers: [domain]) { _ in
            index.indexSearchableItems(items) { error in
                if let error { NSLog("Nearside: Spotlight indexing failed: \(error)") }
                else { NSLog("Nearside: \(items.count) phone apps in Spotlight") }
            }
        }
        UserDefaults.standard.set(hash, forKey: key)
    }

    static func remove() {
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: [domain]) { _ in }
        UserDefaults.standard.removeObject(forKey: "PhoneApps.spotlightSignature")
    }
}

/// The Dock icon: Nearside is a menu-bar app, but while a window of the phone's things is open
/// (a phone app, Messages, Calls, Photos, Files) it shows in the Dock and the app switcher, so the
/// window can be found again.
@MainActor
enum DockPresence {
    /// Phone app windows or the phone window (PhoneWindowManager).
    static var phoneWindowsOpen = false
    /// Nearside's own windows open now, by name.
    private static var open: Set<String> = []

    /// A window opened: the Dock icon, and in front (after Touch ID, a plain activate is refused
    /// and the window opened behind, with nothing in the Dock to find it by).
    static func opened(_ name: String) {
        open.insert(name)
        update()
        PhoneWindowManager.bringToFront()
    }

    static func closed(_ name: String) {
        open.remove(name)
        // Let the close finish before the Dock icon goes (switching policy mid-close drops focus).
        DispatchQueue.main.async { update() }
    }

    static func update() {
        let wanted: NSApplication.ActivationPolicy = phoneWindowsOpen || !open.isEmpty ? .regular : .accessory
        guard NSApp.activationPolicy() != wanted else { return }
        NSApp.setActivationPolicy(wanted)
        if wanted == .regular { PhoneWindowManager.bringToFront() } // otherwise the menu bar may not switch over
    }
}
