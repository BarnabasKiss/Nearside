import Foundation
import Observation

/// Everything the UI shows: connection state, clipboard history, unseen arrivals, setup progress.
@MainActor
@Observable
public final class SyncEngine {
    public enum State: Equatable, Sendable {
        case needsSetup      // never paired: show the setup flow
        case searching       // paired, phone not reachable right now
        case connected
    }

    /// Why the phone can't be reached right now (while `searching`), most to least likely to
    /// fix itself.
    public enum ConnectProblem: String, Error, Sendable, Equatable {
        /// Not seen on this network: asleep, on another Wi-Fi, or Wireless debugging is off.
        case notFound
        /// This computer has no network.
        case offline
        /// Seen on the network, but no connection gets through (guest and office networks
        /// often keep devices apart).
        case unreachable
        /// Connected, but Nearside's helper wouldn't start on it.
        case helperFailed
        /// The phone app is gone (uninstalled): put back automatically.
        case appMissing
        /// The phone refuses this computer's key: it forgot the pairing. Only setup fixes it.
        case notTrusted
        /// Something answers as the phone with a different key (a reset phone, or a stranger).
        case otherPhone

        /// Of several devices answering at once, which failure to report.
        var rank: Int {
            switch self {
            case .notFound, .offline: 0
            case .unreachable: 1
            case .helperFailed, .appMissing: 2
            case .notTrusted: 3
            case .otherPhone: 4
            }
        }

        /// Only setting the phone up again gets past it. Never `otherPhone`: that comes from a
        /// device that hasn't proven anything, and mustn't steer anyone into re-pairing.
        public var needsSetup: Bool { self == .notTrusted }

        /// What the panel says while looking for the phone: a title and what to do.
        /// `computer` is "Mac" or "PC"; `simple`: the setup without Wireless debugging.
        public func advice(phone: String, computer: String, simple: Bool = false) -> (title: String, detail: String) {
            switch self {
            case .notFound where simple:
                ("Looking for \(phone)…",
                 "Keep it nearby on the same Wi-Fi as this \(computer). If it's been a while, open Nearside on the phone once: Android can pause apps it thinks aren't used.")
            case .offline where simple:
                ("Looking for \(phone)…",
                 "This \(computer) isn't on a network. Connect it to the same Wi-Fi as the phone.")
            case .notFound:
                ("Looking for \(phone)…",
                 "Keep it nearby on the same Wi-Fi as this \(computer), with Wireless debugging on, or plug it in. Android can turn Wireless debugging off when the phone changes Wi-Fi.")
            case .offline:
                ("Looking for \(phone)…",
                 "This \(computer) isn't on a network. Connect it to Wi-Fi, or plug the phone in with a USB cable.")
            case .unreachable:
                ("Can't reach \(phone)",
                 "It's on this network, but the network doesn't let this \(computer) reach it. Guest and office Wi-Fi often keep devices apart. Try another Wi-Fi, or a USB cable.")
            case .helperFailed:
                ("Starting Nearside on \(phone)…",
                 "The phone answered, but Nearside didn't start on it. It keeps trying.")
            case .appMissing:
                ("Installing Nearside on \(phone)…",
                 "The Nearside app is no longer on the phone, so it's being installed again.")
            case .notTrusted:
                ("\(phone) no longer accepts this \(computer)",
                 "The phone has forgotten this \(computer), for example because it was removed from Wireless debugging's paired devices. Set it up again to pair them.")
            case .otherPhone:
                ("Another device answers as \(phone)",
                 "A device on this network answers as \(phone) but isn't the phone this \(computer) paired with, so Nearside doesn't connect to it. If you reset your phone or installed a system update on it, set it up again below.")
            }
        }
    }

    /// A file going to or coming from the phone (most recent first in `transfers`).
    public struct Transfer: Identifiable, Equatable, Sendable {
        public enum Direction: Sendable { case toPhone, toMac }
        public enum Status: Equatable, Sendable {
            case inProgress
            case done(URL?) // where it landed on the Mac (toMac), nil for toPhone
            case failed(String)
        }
        public let id: UUID
        public let name: String
        public let direction: Direction
        public var status: Status
    }

    public struct SetupStep: Identifiable, Equatable, Sendable {
        public enum Status: Equatable, Sendable { case pending, running, done, failed(String) }
        public let id: Int
        public let title: String
        public var status: Status
    }

    public private(set) var state: State {
        didSet {
            guard state != oldValue else { return }
            if state == .connected { awayCheck?.cancel(); phoneAway = false } else if oldValue == .connected { checkAwaySoon() }
            if state != .searching { searchProblem = nil; problemStreak = 0 }
        }
    }

    /// Why the last tries to reach the phone failed, while searching; nil until one has.
    /// A key problem shows only once it repeats, so a single garbled handshake doesn't send
    /// anyone off to set the phone up again.
    public private(set) var searchProblem: ConnectProblem?
    @ObservationIgnored private var problemStreak = 0
    /// Trying to reach the phone right now (for a spinner beside "Try Again").
    public var isTrying: Bool { preparing || reinstallingPhoneApp }

    private func noteProblem(_ problem: ConnectProblem) {
        problemStreak = problem == lastProblem ? problemStreak + 1 : 1
        lastProblem = problem
        if problem.rank < ConnectProblem.notTrusted.rank || problemStreak >= 2 { searchProblem = problem }
        if problemStreak == 1 { connectionLog.notice("can't reach the phone: \(problem.rawValue)") }
    }
    @ObservationIgnored private var lastProblem: ConnectProblem?
    /// The phone has been out of reach for a minute (or never reached since launch): its apps
    /// leave this computer's Start menu, Spotlight and launchers until it's back. A brief drop
    /// (Wi-Fi, sleep) doesn't count, so they aren't removed and rebuilt each time.
    public private(set) var phoneAway = false {
        didSet { if phoneAway != oldValue { onPhoneAway?(phoneAway) } }
    }
    public var onPhoneAway: ((Bool) -> Void)?
    @ObservationIgnored private var awayCheck: Task<Void, Never>?

    private func checkAwaySoon() {
        awayCheck?.cancel()
        awayCheck = Task { [weak self] in
            try? await Task.sleep(for: .seconds(60))
            guard let self, !Task.isCancelled, state != .connected else { return }
            phoneAway = true
        }
    }
    /// Connected over a USB cable (steadier and faster than Wi-Fi) rather than Wi-Fi.
    public private(set) var overUSB = false
    /// The phone is plugged in, but another program (adb's server, Android Studio) is using its
    /// USB connection, so it stays on Wi-Fi; it moves to the cable once that lets go.
    public private(set) var usbInUse = false
    public private(set) var phoneName: String
    public private(set) var history: ClipHistory
    /// Phone clips that arrived since the panel was last opened.
    public private(set) var unseenIDs: Set<UUID> = []
    public private(set) var setupSteps: [SetupStep] = []
    public private(set) var isPairing = false
    /// Whether the Nearside app on the phone is linked to the helper (needed for app features).
    public private(set) var appLinked = false
    public private(set) var transfers: [Transfer] = []
    /// Whether Android's phone-wide "pasted from your clipboard" toast is off; nil until read.
    public private(set) var clipboardToastHidden: Bool?

    /// The phone's battery, signal and network while connected; nil until its app reports them.
    public var phoneStatus: PhoneStatus? { statusFeature.status }
    @ObservationIgnored private let statusFeature = PhoneStatusFeature()

    /// Notify once when the phone's battery runs low (see `PhoneStatus.LowBatteryAlert`).
    public var lowBatteryAlert: Bool {
        didSet { defaults.set(lowBatteryAlert, forKey: "lowBatteryAlert") }
    }

    /// The phone's current notifications, newest first (the phone window's notification panel).
    /// Filled while notifications are mirrored; emptied when the phone isn't connected.
    public private(set) var phoneNotifications: [PhoneNotification] = []
    /// What each notification said when last shown here (title and text), kept across reconnects:
    /// the phone sends them all again then, and one that hasn't changed comes back quietly.
    private var shownContent: [String: String] = [:]

    /// Test hook (pictures for the README and website): shows these instead of the phone's own,
    /// and ignores the phone's until the app quits.
    public func showDemoNotifications(_ demo: [PhoneNotification]) {
        demoNotifications = true
        phoneNotifications = demo
    }

    private var demoNotifications = false
    /// Sample content (pictures): nothing is saved, and the phone's clips don't replace it.
    private var demoContent = false

    /// Test hook (pictures for the README and website): sample notifications, clipboard history and
    /// photos in place of the phone's, in memory only (the history file isn't touched), until the
    /// app quits. The newest clip shows as just arrived.
    public func showDemoContent(notifications: [PhoneNotification], clips: [ClipItem], photos: [(PhonePhoto, Data)]) {
        showDemoNotifications(notifications)
        demoContent = true
        history = ClipHistory(items: clips, limit: history.limit)
        unseenIDs = Set(clips.prefix(1).map(\.id))
        self.photos.showDemo(photos)
    }

    /// SMS for the Messages window.
    public let messages = MessagesStore()

    /// The phone's newest photos and screenshots (the panel's strip).
    public let photos = RecentPhotos()
    /// All of the phone's photos, while the Photos window is open.
    public let library = PhotoLibrary()
    /// The phone's Download and Documents folders, while the Files window is open.
    public let files = PhoneFiles()

    /// Show the phone's recent photos in the panel. Turning it off revokes the phone app's photo
    /// permission, so nothing on the phone can list them.
    public var recentPhotos: Bool {
        didSet {
            defaults.set(recentPhotos, forKey: "recentPhotos")
            if !recentPhotos { photos.panelClosed() }
            applyPhotoAccess()
        }
    }

    /// Each new phone screenshot lands in Downloads.
    public var screenshotsToMac: Bool {
        didSet {
            defaults.set(screenshotsToMac, forKey: "screenshotsToMac")
            photos.setWatching("screenshots", screenshotsToMac)
            applyPhotoAccess()
        }
    }

    /// Each new Mac screenshot goes to the phone (Pictures/Nearside).
    public var screenshotsToPhone: Bool {
        didSet {
            defaults.set(screenshotsToPhone, forKey: "screenshotsToPhone")
            macScreenshots.isOn = screenshotsToPhone
        }
    }
    @ObservationIgnored private let macScreenshots = Platforms.current.makeScreenshotWatcher()

    /// Calls on the phone (from its call notifications, so they need notification mirroring).
    public let calls = PhoneCalls()

    /// What's playing on the phone, with its controls.
    public let media = PhoneMedia()

    /// Show what's playing on the phone (the panel's Now Playing).
    public var mediaControls: Bool {
        didSet {
            defaults.set(mediaControls, forKey: "mediaControls")
            if !mediaControls { media.clear() }
            sendMediaWatch()
        }
    }

    /// While the phone plays, the computer's own media controls and keys control it (Control
    /// Center and the play key on a Mac, the media overlay on Windows). The apps do that part.
    public var mediaKeys: Bool {
        didSet { defaults.set(mediaKeys, forKey: "mediaKeys") }
    }

    private func sendMediaWatch() {
        guard state == .connected else { return }
        channel.send(["t": "media-watch", "on": mediaControls])
    }

    /// Show incoming calls on the Mac, with Answer and Decline.
    public var showCalls: Bool {
        didSet {
            defaults.set(showCalls, forKey: "showCalls")
            if !showCalls { if calls.muted { calls.setMuted(false) }; calls.connectionLost() }
        }
    }

    /// Ring on the Mac while a call comes in.
    public var ringOnMac: Bool {
        didSet { defaults.set(ringOnMac, forKey: "ringOnMac") }
    }

    /// Read and send SMS from the Mac. Turning it off revokes the phone app's SMS and contacts
    /// permissions, so nothing on the phone can read texts at all.
    public var textMessages: Bool {
        didSet {
            defaults.set(textMessages, forKey: "textMessages")
            if !textMessages { messages.reset() }
            applySmsAccess()
        }
    }

    /// Sync the clipboard both ways and keep its history (the panel's Clipboard tab). Off: nothing
    /// copied on either device crosses, and nothing is recorded.
    public var clipboardSync: Bool {
        didSet { defaults.set(clipboardSync, forKey: "clipboardSync") }
    }

    /// Mirror the phone's notifications to macOS. Turning it off also revokes the phone app's
    /// notification access, so nothing is read on the phone at all.
    public var mirrorNotifications: Bool {
        didSet {
            defaults.set(mirrorNotifications, forKey: "mirrorNotifications")
            if !mirrorNotifications {
                notifications.removeAll(); phoneNotifications = []
                snooze.forgetHeld()
                if calls.muted { calls.setMuted(false) }
                calls.connectionLost()
            }
            applyNotificationAccess()
        }
    }

    /// Phone apps whose notifications this computer never shows: the phone doesn't send them at
    /// all (and anything that slips through is dropped here). Calls still ring. Per computer.
    public private(set) var mutedApps: Set<String>
    /// Apps that have sent notifications here (package → name), for Settings' list.
    public private(set) var notifyingApps: [String: String]

    public func setApp(_ package: String, muted: Bool) {
        guard !package.isEmpty, mutedApps.contains(package) != muted else { return }
        if muted { mutedApps.insert(package) } else { mutedApps.remove(package) }
        defaults.set(Array(mutedApps).sorted(), forKey: "mutedNotificationApps")
        if muted {
            for note in phoneNotifications where note.package == package {
                notifications.remove(key: note.key)
                snooze.drop(note.key)
            }
            phoneNotifications.removeAll { $0.package == package }
        }
        sendNotificationFilter()
    }

    /// The muted apps to the phone app (on each link; it keeps the last list it was given).
    private func sendNotificationFilter() {
        guard state == .connected else { return }
        channel.send(["t": "notif-filter", "muted": Array(mutedApps).sorted()])
    }

    /// Phone notifications muted (not shown here) until this; `.distantFuture` until turned back on.
    public var notificationsMutedUntil: Date? { snooze.isOn() ? snooze.until : nil }
    private var snooze = NotificationSnooze()

    /// Mutes phone notifications for `hours`, or until `unmuteNotifications()` when nil.
    public func muteNotifications(hours: Int?) {
        let until = hours.map { Date().addingTimeInterval(TimeInterval($0) * 3600) } ?? .distantFuture
        snooze.start(until: until)
        defaults.set(until.timeIntervalSince1970, forKey: "notificationsMutedUntil")
    }

    /// Ends the mute: what arrived meanwhile and is still on the phone appears now.
    public func unmuteNotifications() {
        defaults.removeObject(forKey: "notificationsMutedUntil")
        let waiting = snooze.end(current: phoneNotifications)
        guard state == .connected, mirrorNotifications, !demoNotifications else { return }
        for (note, quiet) in waiting.reversed() { // oldest first, so the newest ends on top
            notifications.show(key: note.key, package: note.package, app: note.app, title: note.title, text: note.text,
                               iconPNG: nil, actions: note.actions, quiet: quiet)
        }
    }

    /// Called for every clip that arrives from the phone (drives the arrival toast).
    public var onArrival: ((ClipItem) -> Void)?

    public var historyLimit: Int {
        get { history.limit }
        set { history.limit = newValue; persist() }
    }

    private let apkURL: URL?
    private let defaults = UserDefaults.standard
    private let link = HelperLink()
    /// The link to the phone app itself (the setup without Wireless debugging).
    private let direct = DirectChannel()
    /// The link to the phone: the helper over adb, or the app directly.
    private var channel: PhoneChannel { connectionMode == .direct ? direct : link }

    /// How this computer reaches the phone: through Wireless debugging (every feature), or
    /// straight to the Nearside app (fewer features, no developer options).
    public enum ConnectionMode: String, Sendable { case wirelessDebugging, direct }
    public private(set) var connectionMode: ConnectionMode = .wirelessDebugging {
        didSet {
            guard connectionMode != oldValue else { return }
            // The first connection's grants and readings (Wireless debugging's) are redone on the
            // new link: done over the simple one, they did nothing.
            grantsApplied = false
            clipboardToastHidden = nil
            onConnectionModeChanged?(connectionMode)
        }
    }
    /// The connection mode changed (the apps adjust what they offer, such as "Open on Mac").
    public var onConnectionModeChanged: ((ConnectionMode) -> Void)?

    /// The phone's key for the direct link (pinned when pairing), as hex.
    @ObservationIgnored private var directPhoneKey: Data? {
        get { defaults.string(forKey: "directPhoneKey").flatMap { Data(hex: $0) } }
        set { defaults.set(newValue?.hex, forKey: "directPhoneKey"); saveSettingsNow() }
    }

    /// A pairing for the direct link in progress: its code (a link to show as a QR code).
    public private(set) var directPairing: DirectPairingOffer?
    @ObservationIgnored private var directPairingTask: Task<Void, Never>?

    /// Shows a pairing code for the setup without Wireless debugging and waits (ten minutes at
    /// most) for the phone that scans it. Paired, the computer connects to it from then on.
    public func startDirectPairing() {
        guard directPairing == nil, let offer = DirectPairingOffer.make(computerName: Platforms.current.computerName) else { return }
        directPairing = offer
        setupLog.notice("showing a pairing code for the simple setup")
        directPairingTask = Task {
            let paired = await Task.detached { offer.complete(within: 600) }.value
            guard directPairing == offer else { return }
            directPairing = nil
            guard let paired else { return setupLog.notice("no phone paired within ten minutes") }
            directPhoneKey = paired.phoneKey
            setPhoneName(paired.model)
            setupLog.notice("paired directly with \(paired.model)")
            switchToDirect()
        }
    }

    public func cancelDirectPairing() {
        directPairingTask?.cancel()
        directPairing = nil
    }

    /// Whether a feature works over this connection: the simple setup has no shell, so no phone
    /// apps, call audio, webcam or browsing files. (Off in Settings is separate.)
    public func isAvailable(_ id: FeatureID) -> Bool {
        id.requires.isSubset(of: channel.capabilities)
    }

    /// Whether this connection runs the shell helper (Wireless debugging): settings that act
    /// through it (Android's own clipboard-access messages, say) are locked without it.
    public var hasShell: Bool { channel.capabilities.contains(.shell) }

    /// Paired for the simple setup already: moving back to it needs no new code.
    public var hasDirectPairing: Bool { directPhoneKey != nil }

    /// Moves from the simple setup to Wireless debugging ("Get more features"): setup runs again
    /// from the Wireless debugging steps; the phone app is already there. The direct pairing is
    /// kept, so moving back needs no new code.
    public func useWirelessDebugging() {
        guard connectionMode == .direct else { return }
        direct.send(["t": "direct-stop"]) // the phone stops listening, unless another computer uses it
        direct.disconnect()
        connectionMode = .wirelessDebugging
        defaults.set(ConnectionMode.wirelessDebugging.rawValue, forKey: "connectionMode")
        defaults.set(false, forKey: "setupComplete")
        saveSettingsNow()
        setupSteps = []
        state = .needsSetup
        setupLog.notice("moving up to Wireless debugging")
    }

    /// Back to the simple setup with the phone paired for it before (`hasDirectPairing`);
    /// otherwise pair with `startDirectPairing()`.
    public func useSimpleSetup() {
        guard connectionMode == .wirelessDebugging, directPhoneKey != nil else { return }
        link.send(["t": "direct-start"]) // the phone starts listening again
        switchToDirect()
    }

    private func switchToDirect() {
        if connectionMode != .direct {
            link.disconnect()
            Task.detached { Native.disconnect() }
        }
        connectionMode = .direct
        defaults.set(ConnectionMode.direct.rawValue, forKey: "connectionMode")
        defaults.set(true, forKey: "setupComplete")
        saveSettingsNow()
        state = .searching
        searchingSince = Date()
        setupLog.notice("using the simple setup")
        tryAgainNow()
    }
    /// The features that own their messages (more move here over time).
    @ObservationIgnored let registry = FeatureRegistry()
    private let notifications = Platforms.current.makeNotifications()
    /// adb serial of the phone we're connected to right now (for one-off adb commands).
    private var adbSerial: String?
    private var pasteboard: (any Clipboard)!
    private var preparing = false
    private var started = false
    private var displayRequests: [Int: CheckedContinuation<HelperReply?, Never>] = [:]
    private var nextDisplayRequest = 1
    /// Another Mac is using the phone (its name): this one waits until it's free, or until
    /// `useHere()`. Phone-app windows closed when it took over.
    public private(set) var inUseOn: String?

    /// When to try reaching the phone next. Each try browses the network (which wakes the phone),
    /// so while it can't be found the gap grows from 3 s to a minute; a network change or the Mac
    /// waking up tries again at once. While another Mac has the phone, once a minute.
    @ObservationIgnored private var nextAttempt = Date.distantPast
    /// When this search began (launch, or the connection lost): every 3 s for its first minute.
    @ObservationIgnored private var searchingSince = Date()
    @ObservationIgnored private var ticks = 0
    @ObservationIgnored private var failedAttempts = 0
    /// The phone's permissions, applied on the first connection of each launch (and after the
    /// phone app is reinstalled or updated), not on every reconnect: each is a command on the phone.
    @ObservationIgnored private var grantsApplied = false

    /// The phone works with several computers at once (true) or one at a time: a phone-wide
    /// setting, kept on the phone. nil until the phone has said (it does on each connection).
    public private(set) var sharedPhone: Bool?
    /// The other computers connected to the phone now (their names), while it's shared.
    public private(set) var otherComputers: [String] = []
    /// Sharing is experimental: while it's on, what it does is logged (names and counts, never
    /// clipboard or notification content).
    @ObservationIgnored private let sharingLog = Log("sharing")

    /// Turns sharing on or off for the phone, and so for every computer paired with it. Off with
    /// others connected: this computer keeps the phone and they lose it, as when one takes it over.
    public func setSharedPhone(_ on: Bool) {
        guard state == .connected else { return }
        sharingLog.notice("turned \(on ? "on" : "off") here")
        sharedPhone = on
        channel.send(["t": "set-shared", "on": on])
    }

    /// "Use on this Mac": take the phone back from the other Mac.
    public func useHere() {
        inUseOn = nil
        link.passive = false
        tryAgainNow()
    }

    private func tryAgainNow() {
        failedAttempts = 0
        if state == .searching { searchingSince = Date() } // another quick minute
        nextAttempt = .distantPast
        tick()
    }

    /// "Try Again", and the panel opening: look for the phone now rather than at the next
    /// scheduled try (which may be a minute away after many misses). While another computer has
    /// the phone this asks without taking it (passively): it joins if the phone was shared since.
    public func retryNow() {
        guard state == .searching else { return }
        tryAgainNow()
    }

    /// The gap after `failures` failed tries in a row: 3, 6, 12, 24, 48, 60, 60… seconds. In the
    /// first minute of a search (`searchingFor`, seconds) always 3: just after launch or a lost
    /// connection the phone often can't be found yet for a few seconds (the network's discovery is
    /// still filling in, or the phone app is restarting), and a growing gap made the connection
    /// wait up to a minute after it was findable.
    nonisolated static func retryDelay(afterFailures failures: Int, searchingFor: TimeInterval = .infinity) -> TimeInterval {
        if searchingFor < 60 { return 3 }
        return min(60, 3 * pow(2, Double(max(0, failures - 1))))
    }

    /// The phone's "Stop" on its apps-open notification: close every phone-app window.
    public var onPhoneAppsStop: (() -> Void)?
    /// A web link shared from the phone (http or https only, see `SharedText`), after a click on
    /// its notification: open it here.
    public var onOpenLink: ((URL) -> Void)?
    /// A phone notification to open in a Mac window: (key, package, app name).
    public var onOpenNotificationOnMac: ((String, String, String) -> Void)?

    public init(apkURL: URL?) {
        self.apkURL = apkURL
        let limit = defaults.object(forKey: "historyLimit") as? Int ?? 200
        history = ClipHistory.load(from: Paths.history, limit: limit)
        phoneName = defaults.string(forKey: "phoneName") ?? "Phone"
        mirrorNotifications = defaults.object(forKey: "mirrorNotifications") as? Bool ?? true
        clipboardSync = defaults.object(forKey: "clipboardSync") as? Bool ?? true
        mutedApps = Set(defaults.stringArray(forKey: "mutedNotificationApps") ?? [])
        notifyingApps = defaults.dictionary(forKey: "notifyingApps") as? [String: String] ?? [:]
        if let until = defaults.object(forKey: "notificationsMutedUntil") as? Double {
            snooze = NotificationSnooze(until: Date(timeIntervalSince1970: until))
        }
        textMessages = defaults.object(forKey: "textMessages") as? Bool ?? true
        lowBatteryAlert = defaults.object(forKey: "lowBatteryAlert") as? Bool ?? true
        recentPhotos = defaults.object(forKey: "recentPhotos") as? Bool ?? true
        screenshotsToMac = defaults.bool(forKey: "screenshotsToMac")
        screenshotsToPhone = defaults.bool(forKey: "screenshotsToPhone")
        showCalls = defaults.object(forKey: "showCalls") as? Bool ?? true
        ringOnMac = defaults.object(forKey: "ringOnMac") as? Bool ?? true
        mediaControls = defaults.object(forKey: "mediaControls") as? Bool ?? true
        mediaKeys = defaults.object(forKey: "mediaKeys") as? Bool ?? true
        // Set up = completed the pairing flow, which is the only place a phone (its serial and
        // its key) gets pinned. A setup from before key pinning has no key: it pairs once more.
        let mode = ConnectionMode(rawValue: defaults.string(forKey: "connectionMode") ?? "") ?? .wirelessDebugging
        let paired = defaults.bool(forKey: "setupComplete") && (mode == .direct
            ? defaults.string(forKey: "directPhoneKey") != nil
            : defaults.string(forKey: "phoneSerial") != nil && Native.pinnedKey != nil)
        state = paired ? .searching : .needsSetup
        connectionMode = mode
    }

    // MARK: Lifecycle

    public func start() {
        guard !started else { return }
        started = true
        searchingSince = Date()
        pasteboard = Platforms.current.makeClipboard { [weak self] text in self?.macCopied(text) }
        pasteboard.start()
        checkAwaySoon() // not reached within a minute of starting: away

        for feature: Feature in [photos, library, messages, calls, media, files, statusFeature] { registry.register(feature) }
        // Features whose state is still the engine's.
        let engineFeatures: [(FeatureID, Set<String>)] = [
            (.notifications, ["notif", "notif-active", "notif-removed"]),
            (.clipboard, ["clip"]),
            (.sharedText, ["shared-text"]),
            (.transfers, ["file-ready", "share-failed"]),
            (.phoneApps, ["display-ticket", "display-apps", "display-icons", "display-layouts", "apps-stop"]),
        ]
        for (id, types) in engineFeatures {
            registry.register(EngineFeature(id, types) { [weak self] in self?.handleFeature($0) })
        }
        statusFeature.onLowBattery = { [weak self] status in
            guard let self, lowBatteryAlert else { return }
            notifications.showLocal(id: "low-battery", title: "\(phoneName) battery low", body: "\(status.battery)% left. Charge it soon.")
        }
        registry.isEnabled = { [weak self] id in
            guard let self else { return false }
            switch id {
            case .recentPhotos: return recentPhotos || screenshotsToMac
            case .calls: return showCalls && mirrorNotifications
            case .nowPlaying: return mediaControls
            default: return true
            }
        }
        link.onMessage = { [weak self] message in self?.handle(message) }
        link.onStuck = { [weak self] in
            guard let self, let serial = adbSerial, !preparing else { return }
            connectionLog.notice("the helper isn't answering; starting it again")
            preparing = true
            Task {
                await Task.detached { Adb.stopHelper(serial) }.value
                preparing = false
                tryAgainNow()
            }
        }
        messages.transport = { [weak self] message in
            guard let self else { return }
            guard self.state == .connected else { return MessageTrace.dropped(message, "not connected") }
            guard self.textMessages else { return MessageTrace.dropped(message, "text messages are off") }
            self.channel.send(message)
        }
        notifications.onDismiss = { [weak self] key in
            guard let self else { return }
            if key.hasPrefix(Self.linkNotificationPrefix) { offeredLinks[key] = nil; return }
            guard !key.hasPrefix(Self.fileNotificationPrefix) else { return } // ours, not the phone's
            channel.send(["t": "notif-dismiss", "key": key])
        }
        notifications.onOpen = { [weak self] key in
            if key.hasPrefix(Self.linkNotificationPrefix) {
                // Only a link this computer offered (its notification's key), once.
                if let url = self?.offeredLinks.removeValue(forKey: key) { self?.onOpenLink?(url) }
                return
            }
            if key.hasPrefix(Self.fileNotificationPrefix) {
                let path = String(key.dropFirst(Self.fileNotificationPrefix.count))
                Platforms.current.reveal(URL(fileURLWithPath: path))
                return
            }
            self?.channel.send(["t": "notif-open", "key": key])
        }
        notifications.onOpenOnMac = { [weak self] key, pkg, app in
            self?.onOpenNotificationOnMac?(key, pkg, app)
        }
        notifications.onAction = { [weak self] key, index, text in
            var message: [String: Any] = ["t": "notif-action", "key": key, "i": index]
            if let text { message["text"] = text }
            self?.channel.send(message)
        }
        try? FileManager.default.removeItem(at: Self.photoCache)
        photos.send = { [weak self] in self?.channel.send($0) }
        library.send = { [weak self] in self?.channel.send($0) }
        files.list = { [weak self] path in
            guard let self, state == .connected, adbSerial != nil else { return nil }
            return await Task.detached { Adb.list(path) }.value
        }
        calls.send = { [weak self] in self?.channel.send($0) }
        media.send = { [weak self] in self?.channel.send($0) }
        calls.onAudioRoute = { [weak self] in self?.routeCallAudio(toMac: $0) }
        photos.onNewScreenshot = { [weak self] in self?.receiveScreenshot($0) }
        if screenshotsToMac { photos.setWatching("screenshots", true) }
        macScreenshots.onNew = { [weak self] url in self?.sendScreenshot(url) }
        macScreenshots.isOn = screenshotsToPhone
        direct.onMessage = { [weak self] message in self?.handle(message) }
        direct.onDisconnect = { [weak self] in self?.connectionLost() }
        link.onDisconnect = { [weak self] in self?.connectionLost() }

        // Keep the helper and tunnel alive: whenever we're idle, try to (re)establish them.
        let ticker = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        ticker.tolerance = 0.5
        ticker.fire()
        // A new network (or the same one back) or the Mac waking: the phone may be reachable now.
        // A connection made on the old network is dead even if TCP hasn't noticed: drop it first.
        Platforms.current.watchReachability { [weak self] in
            Task { @MainActor in
                guard let self else { return }
                if self.state == .connected, await Task.detached(operation: { Native.dropIfNetworkChanged() }).value {
                    self.log.info("network changed under the connection; reconnecting")
                }
                self.tryAgainNow()
            }
        }
        // Android forgets an adb authorisation after 7 days without a fresh connection: reconnect
        // once a day, never while phone-app windows are open (it would cut them).
        var renewed = Date()
        Timer.scheduledTimer(withTimeInterval: 3600, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard Date().timeIntervalSince(renewed) > 24 * 3600, !Native.hasOpenWindows,
                      let pinned = self?.pinnedSerial else { return }
                renewed = Date()
                Task.detached { Adb.renewAuthorization(pinned: pinned) }
            }
        }
    }

    /// The link to the phone ended (either kind).
    private func connectionLost() {
        guard state == .connected else { return }
        registry.disconnected()

        state = .searching
        searchingSince = Date()
        appLinked = false
        otherComputers = []
        phoneNotifications = [] // the phone sends them all again when it's back
        notifications.removeAll() // from this computer's list too (back, quietly, on reconnect)
        snooze.forgetHeld() // and they're held again
    }

    /// Hardware serial of the one phone we work with; nothing else is ever connected to.
    private var pinnedSerial: String? {
        get { defaults.string(forKey: "phoneSerial") }
        set { defaults.set(newValue, forKey: "phoneSerial"); saveSettingsNow() }
    }

    private func tick() {
        // Notifications cleared on this Mac: every 15 s is soon enough (each look is two calls to
        // the notification service).
        ticks += 1
        if state == .connected, mirrorNotifications, ticks % 5 == 0 { notifications.reconcile() }
        if snooze.until != nil, !snooze.isOn() { unmuteNotifications() }
        overUSB = state == .connected && Native.isOverUSB
        let busy = state == .connected && !overUSB && pinnedSerial.map(Native.usbInUse) == true
        if busy != usbInUse { usbInUse = busy }
        let connection = state != .connected ? "\(state)" : overUSB ? "connected over USB" : busy ? "connected over Wi-Fi (USB in use by another program)" : "connected over Wi-Fi"
        if connection != loggedConnection {
            loggedConnection = connection
            connectionLog.notice(connection)
        }
        // The setup without Wireless debugging: find the phone's app and connect, that's all.
        if connectionMode == .direct {
            guard state != .needsSetup, direct.isIdle, let key = directPhoneKey, Date() >= nextAttempt else { return }
            registry.capabilities = direct.capabilities
            nextAttempt = Date().addingTimeInterval(Self.retryDelay(afterFailures: failedAttempts, searchingFor: Date().timeIntervalSince(searchingSince)))
            failedAttempts += 1
            direct.connect(pinnedKey: key)
            return
        }
        registry.capabilities = link.capabilities
        moveToUSBIfPluggedIn()
        // Only ever talk to the phone pinned during the user-run pairing flow; no discovery
        // of "whatever phone is around" (that would let a look-alike device be adopted).
        guard link.isIdle, !preparing, !isPairing, !reinstallingPhoneApp, state == .searching || state == .connected,
              let pinned = pinnedSerial, Date() >= nextAttempt else { return }
        preparing = true
        Task {
            var result = await Task.detached { Adb.prepareHelper(pinned: pinned) }.value
            // Connected: check the phone app on this connection (an update restarts the helper).
            if case .success = result, await updatePhoneAppIfNeeded(pinned: pinned) {
                result = await Task.detached { Adb.prepareHelper(pinned: pinned) }.value
            }
            preparing = false
            let phone: Adb.Phone
            switch result {
            case .success(let p): phone = p
            case .failure(let problem):
                if state == .searching { noteProblem(problem) }
                // The phone app was uninstalled: put it back (once a launch; after that the
                // panel shows why it didn't work).
                if problem == .appMissing, !reinstalledMissingApp, apkURL != nil {
                    reinstalledMissingApp = true
                    log.notice("the phone app is missing; installing it again")
                    reinstallPhoneApp()
                    return
                }
                failedAttempts += 1
                nextAttempt = Date().addingTimeInterval(Self.retryDelay(afterFailures: failedAttempts,
                                                                        searchingFor: Date().timeIntervalSince(searchingSince)))
                return
            }
            failedAttempts = 0
            // Another Mac has it: ask again in a minute whether it's free ("busy" answers this).
            nextAttempt = inUseOn != nil ? Date().addingTimeInterval(60) : .distantPast
            adopt(phone)
            link.connect()
        }
    }

    @ObservationIgnored private var movingToUSB = false
    @ObservationIgnored private var loggedConnection = ""
    @ObservationIgnored private let connectionLog = Log("connection")
    @ObservationIgnored private let setupLog = Log("setup")

    /// The phone plugged in while connected over Wi-Fi: move to the cable. The helper link and
    /// any open windows drop and resume on it within a second or two. (Unplugging needs nothing:
    /// the connection ends and the next try finds Wi-Fi.)
    private func moveToUSBIfPluggedIn() {
        guard state == .connected, !overUSB, !movingToUSB, !preparing, let pinned = pinnedSerial,
              Native.pluggedIn(pinned) != nil else { return }
        movingToUSB = true
        Task {
            let moved = await Task.detached { Native.moveToUSB(pinned: pinned) }.value
            movingToUSB = false
            if moved { log.info("moved to USB") }
        }
    }

    /// The phone app bundled in this Mac app, by versionCode (Info.plist, from bundle.sh).
    private let bundledAppVersion = Platforms.current.bundledPhoneAppVersion
    /// Checked once per launch (and never while another Mac has the phone: its helper would stop).
    private var checkedPhoneApp = false
    @ObservationIgnored private let log = Log("phone-app")
    /// The phone app couldn't be updated: shown in the panel until fixed.
    public private(set) var phoneAppProblem: PhoneAppProblem?
    public private(set) var reinstallingPhoneApp = false
    @ObservationIgnored private var reinstalledMissingApp = false

    public enum PhoneAppProblem: Equatable {
        /// The installed app was signed with another key, so it must be replaced (`reinstallPhoneApp`).
        case otherSignature
        case failed(String)
    }

    /// True if the phone app was updated (its helper then needs starting again).
    private func updatePhoneAppIfNeeded(pinned: String) async -> Bool {
        guard !checkedPhoneApp, inUseOn == nil, let apk = apkURL, let version = bundledAppVersion, version > 0 else { return false }
        let outcome = await Task.detached(operation: { Adb.updateAppIfOutdated(pinned: pinned, apk: apk, version: version) }).value
        if outcome != .unknown { checkedPhoneApp = true }
        switch outcome {
        case .unknown: break
        case .upToDate: phoneAppProblem = nil
        case .updated:
            phoneAppProblem = nil
            grantsApplied = false // apply them to the new app at its first hello
            log.info("updated the phone app to \(version)")
            return true
        case .otherSignature: phoneAppProblem = .otherSignature
        case .failed(let message):
            phoneAppProblem = .failed(Self.friendly(message))
            log.error("phone app update failed: \(message)")
        }
        return false
    }

    /// The simple setup's update: the APK goes over the direct link, and the phone asks the user
    /// to install it (a notification; Android confirms every update of an app from a browser).
    /// Once a launch, and only to a phone app that says its version.
    private func updatePhoneAppDirectly(installed: Int?) {
        guard !checkedPhoneApp, let installed, let apk = apkURL, let version = bundledAppVersion, version > installed else { return }
        checkedPhoneApp = true
        log.info("offering the phone app \(version) over the direct link (it has \(installed))")
        Task {
            if await direct.push(apk, folder: "update") == nil { log.error("couldn't send the phone app update") }
        }
    }

    /// Replaces a phone app signed with another key (after the user agreed in the panel).
    public func reinstallPhoneApp() {
        guard let pinned = pinnedSerial, let apk = apkURL, !reinstallingPhoneApp else { return }
        reinstallingPhoneApp = true
        link.disconnect()
        Task {
            let r = await Task.detached { Adb.reinstallApp(pinned: pinned, apk: apk) }.value
            reinstallingPhoneApp = false
            grantsApplied = false // a new install has none
            phoneAppProblem = r.ok ? nil : .failed(Self.friendly(r.out))
            tick()
        }
    }

    private func adopt(_ phone: Adb.Phone) {
        adbSerial = phone.serial
        if let model = phone.model {
            setPhoneName(model)
        } else {
            // The phone was too slow to say (just after waking): ask again once it's connected.
            let serial = phone.serial
            Task {
                if let model = await onPhone(serial: serial, { Adb.model(serial) }) { setPhoneName(model) }
            }
        }
    }

    private func setPhoneName(_ model: String) {
        phoneName = model
        defaults.set(model, forKey: "phoneName")
    }

    /// Runs a command for setting up the phone, off the main thread. The phone can be slow to
    /// answer just after it wakes, so one that fails is tried twice more, 5 s apart, while the
    /// same phone stays connected and `stillWanted` holds (a setting changed meanwhile has its
    /// own run). nil when it never worked.
    private func onPhone<T: Sendable>(serial: String, stillWanted: @escaping @MainActor () -> Bool = { true },
                                      _ work: @escaping @Sendable () -> T?) async -> T? {
        for attempt in 0..<3 {
            if attempt > 0 {
                try? await Task.sleep(for: .seconds(5))
                guard state == .connected, adbSerial == serial, stillWanted() else { return nil }
            }
            if let result = await Task.detached(operation: work).value { return result }
        }
        return nil
    }

    // MARK: Phone-app requests (see PhoneApps.swift)

    func nextDisplayRequestID() -> Int {
        defer { nextDisplayRequest += 1 }
        return nextDisplayRequest
    }

    func registerDisplayRequest(_ req: Int, _ continuation: CheckedContinuation<HelperReply?, Never>) {
        displayRequests[req] = continuation
    }

    func finishDisplayRequest(_ req: Int, with value: HelperReply?) {
        displayRequests.removeValue(forKey: req)?.resume(returning: value)
    }

    func sendToHelper(_ message: [String: Any]) { channel.send(message) }

    // MARK: Call audio

    @ObservationIgnored private var callAudio: CallAudioSession?

    /// A phone call's sound and microphone to this Mac, or back to the phone.
    private func routeCallAudio(toMac: Bool) {
        callAudio?.onEnded = nil
        callAudio?.stop()
        callAudio = nil
        guard toMac else { return }
        guard isAvailable(.callAudio) else { calls.audioEnded(); return } // the simple setup
        let session = CallAudioSession(token: Token.value) { [weak self] in await self?.displayTicket() }
        session.onEnded = { [weak self, weak session] in
            Task { @MainActor in
                guard let self, let session, self.callAudio === session else { return }
                self.callAudio = nil
                self.calls.audioEnded()
            }
        }
        callAudio = session
        session.start()
    }

    // MARK: Messages

    private func handle(_ message: [String: Any]) {
        if registry.dispatch(message) { return }
        switch message["t"] as? String {
        case "hello":
            registry.phoneSaidHello(message)
            if connectionMode == .direct {
                failedAttempts = 0
                updatePhoneAppDirectly(installed: (message["version"] as? NSNumber)?.intValue)
            }
            state = .connected
            inUseOn = nil // the phone is ours again
            sharedPhone = message["shared"] as? Bool ?? false
            if sharedPhone == true { sharingLog.notice("connected; the phone is shared") }
            // On every connection, so a setting changed while the phone was away reaches it.
            applyPhotoAccess()
            sendNotificationFilter() // this computer's muted apps (the phone keeps the last list)
            if mediaControls { sendMediaWatch() }
            guard !grantsApplied else {
                // Texts may have changed while the phone was away (its observer only reports to a Mac).
                if textMessages, messages.isOpen { messages.refresh() }
                return
            }
            grantsApplied = true
            applyNotificationAccess()
            if let serial = adbSerial {
                Task {
                    _ = await onPhone(serial: serial) { Adb.grantPostNotifications(serial) ? true : nil }
                    _ = await onPhone(serial: serial) { Adb.grantPhoneStatus(serial) ? true : nil }
                    clipboardToastHidden = await onPhone(serial: serial) { Adb.clipboardToastHidden(serial) }
                }
            }
            applySmsAccess()
        case "app":
            appLinked = message["linked"] as? Bool ?? false
            if appLinked { sendNotificationFilter() }
            // Calls are kept while the app relinks: its catch-up ("notif-active") prunes ended ones.
            if appLinked { registry.appLinked() } else { registry.appUnlinked() }
        case "shared":
            sharedPhone = message["on"] as? Bool ?? false
            sharingLog.notice("the phone is \(sharedPhone == true ? "shared now" : "no longer shared")")
        case "computers":
            let names = message["names"] as? [String] ?? []
            if names != otherComputers, sharedPhone == true || !names.isEmpty {
                sharingLog.notice("\(names.count) other computer(s) connected\(names.isEmpty ? "" : ": \(names.joined(separator: ", "))")")
            }
            otherComputers = names
        case "busy", "taken-over":
            // Another Mac uses the phone now: wait (politely) instead of taking it back.
            inUseOn = (message["by"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? "another Mac"
            NSLog("Nearside: phone in use on another Mac; waiting")
            link.passive = true
            link.disconnect()
            onPhoneAppsStop?()
        default:
            MessageTrace.dropped(message, "no feature or engine handler takes it")
        }
    }

    /// The messages of the features whose state is still the engine's (see `EngineFeature`).
    private func handleFeature(_ message: [String: Any]) {
        switch message["t"] as? String {
        case "file-ready":
            receiveFile(message)
        case "share-failed":
            if let pkg = message["pkg"] as? String { onShareFailed?(pkg, message["accepts"] as? Bool ?? false) }
        case "shared-text":
            // Sent on purpose from the phone's share sheet: a link opens, other text is ready to
            // paste (even with clipboard sync off).
            guard state == .connected, !demoContent, let text = message["text"] as? String,
                  !text.isEmpty, text.count <= 100_000 else { return }
            if let url = SharedText.link(in: text) {
                offerLink(url)
                return
            }
            receivedClip = (text, Date()) // not sent back as a copy made here
            pasteboard.write(text)
            let item = history.add(text, source: .android)
            unseenIDs.insert(item.id)
            persist()
            onArrival?(item)
        case "display-ticket", "display-apps", "display-icons", "display-layouts":
            if let req = message["req"] as? Int, let waiting = displayRequests.removeValue(forKey: req) {
                waiting.resume(returning: HelperReply(message))
            }
        case "apps-stop":
            onPhoneAppsStop?()
        case "clip":
            guard state == .connected, clipboardSync, !demoContent, let text = message["text"] as? String, !text.isEmpty else { return }
            // Already the newest here (the same clip again, as another computer echoes it): no new
            // item, no toast.
            guard history.items.first?.text != text else {
                if sharedPhone == true { sharingLog.notice("a clip this computer has already came again; ignored") }
                return
            }
            receivedClip = (text, Date())
            pasteboard.write(text)
            let item = history.add(text, source: .android)
            unseenIDs.insert(item.id)
            persist()
            onArrival?(item)
        case "notif":
            guard mirrorNotifications, !demoNotifications, let key = message["key"] as? String else { return }
            let package = message["pkg"] as? String ?? ""
            if mutedApps.contains(package) { return }
            if let app = message["app"] as? String, !package.isEmpty, notifyingApps[package] != app, notifyingApps.count < 500 {
                notifyingApps[package] = app
                defaults.set(notifyingApps, forKey: "notifyingApps")
            }
            let actions: [PhoneNotification.Action] = (message["actions"] as? [[String: Any]] ?? []).compactMap { action in
                guard let title = action["title"] as? String else { return nil }
                return .init(title: title, isReply: action["reply"] as? Bool ?? false)
            }
            let note = PhoneNotification(key: key, package: message["pkg"] as? String ?? "",
                                         app: message["app"] as? String ?? "Phone",
                                         title: message["title"] as? String ?? "",
                                         text: message["text"] as? String ?? "",
                                         posted: (message["when"] as? NSNumber).map { Date(timeIntervalSince1970: $0.doubleValue / 1000) } ?? Date(),
                                         actions: actions)
            phoneNotifications.removeAll { $0.key == key }
            phoneNotifications.append(note)
            phoneNotifications.sort { $0.posted > $1.posted }
            if snooze.isOn() {
                // An update to one shown before the mute: take the old copy down (its buttons
                // may no longer match the phone's); it's shown again when the mute ends.
                notifications.remove(key: key)
                snooze.hold(key, quiet: message["quiet"] as? Bool ?? false)
                return
            }
            let content = note.title + "\u{1}" + note.text
            let unchanged = shownContent[key] == content
            if shownContent.count >= 500, !unchanged { shownContent.removeAll() } // bounded; only costs a banner
            shownContent[key] = content
            notifications.show(key: key, package: note.package, app: note.app, title: note.title, text: note.text,
                               iconPNG: (message["icon"] as? String).flatMap { Data(base64Encoded: $0) },
                               actions: actions.map { .init(title: $0.title, isReply: $0.isReply) },
                               quiet: unchanged || message["quiet"] as? Bool ?? false)
        case "notif-active":
            if mirrorNotifications, !demoNotifications, let keys = message["keys"] as? [String] {
                notifications.keepOnly(Set(keys))
                calls.keepOnly(Set(keys))
                snooze.keepOnly(Set(keys))
                phoneNotifications.removeAll { !keys.contains($0.key) }
                shownContent = shownContent.filter { keys.contains($0.key) }
            }
        case "notif-removed":
            if !demoNotifications, let key = message["key"] as? String {
                notifications.remove(key: key)
                snooze.drop(key)
                phoneNotifications.removeAll { $0.key == key }
                shownContent[key] = nil
            }
        default:
            break
        }
    }

    // MARK: Notification panel (the phone window)

    /// Opens a phone notification from this computer's list: in a window here, or on the phone.
    public func openPhoneNotification(_ note: PhoneNotification, here: Bool) {
        guard state == .connected else { return }
        if here, !note.package.isEmpty {
            onOpenNotificationOnMac?(note.key, note.package, note.app)
        } else {
            channel.send(["t": "notif-open", "key": note.key])
        }
    }

    /// Dismisses a phone notification, as swiping it away on the phone would.
    public func dismissPhoneNotification(_ key: String) {
        phoneNotifications.removeAll { $0.key == key }
        notifications.remove(key: key)
        snooze.drop(key)
        channel.send(["t": "notif-dismiss", "key": key])
    }

    /// Dismisses them all.
    public func clearPhoneNotifications() {
        phoneNotifications.map(\.key).forEach(dismissPhoneNotification)
    }

    /// One of its buttons; `text` for a reply.
    public func runPhoneNotificationAction(_ key: String, index: Int, text: String? = nil) {
        var message: [String: Any] = ["t": "notif-action", "key": key, "i": index]
        if let text { message["text"] = text }
        channel.send(message)
    }

    // MARK: Files

    private static let fileNotificationPrefix = "file:"
    private static let linkNotificationPrefix = "link:"
    /// Links shared from the phone, offered in a notification and not opened yet (by its key).
    private var offeredLinks: [String: URL] = [:]

    /// A link shared from the phone: a notification with an Open button, not opened by itself.
    /// A security choice: any app on the phone can start a share, so a web page only opens on
    /// this computer when the person here says so.
    private func offerLink(_ url: URL) {
        let key = Self.linkNotificationPrefix + UUID().uuidString
        if offeredLinks.count >= 20, let any = offeredLinks.keys.first { offeredLinks[any] = nil } // kept bounded
        offeredLinks[key] = url
        connectionLog.notice("a link shared from the phone; offered in a notification")
        notifications.showLocal(id: key, title: "Link from \(phoneName)",
                                body: "\(url.host ?? "")\n\(String(url.absoluteString.prefix(300)))", button: "Open")
    }

    /// Sends files to the phone's Download/Nearside folder, one after another.
    /// Into Download/Nearside, or `folder` (one the Files window shows: Download, Documents or
    /// a folder in them), which is read again once they're there.
    public func sendFiles(_ urls: [URL], to folder: String? = nil) {
        guard state == .connected else { return }
        if connectionMode == .direct, folder == nil { return sendDirect(urls) }
        guard let serial = adbSerial else { return }
        if let folder, !PhoneFiles.allowed(folder) { return }
        let jobs = urls.map { url in (url, Transfer(id: UUID(), name: url.lastPathComponent, direction: .toPhone, status: .inProgress)) }
        for (_, transfer) in jobs { addTransfer(transfer) }
        Task {
            for (url, transfer) in jobs {
                var isDirectory: ObjCBool = false
                guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory), !isDirectory.boolValue else {
                    setStatus(transfer.id, .failed("Folders can't be sent yet"))
                    continue
                }
                let result = await Task.detached { folder.map { Adb.push(serial, file: url, to: $0) } ?? Adb.push(serial, file: url) }.value
                switch result {
                case .success(let name):
                    setStatus(transfer.id, .done(nil))
                    var received: [String: Any] = ["t": "file-received", "name": name]
                    if let folder { received["folder"] = String(folder.dropFirst("/sdcard/".count)) } // "Documents/Receipts"
                    channel.send(received)
                case .failure(let error):
                    setStatus(transfer.id, .failed(Self.friendly(error.message)))
                }
            }
            if let folder, files.isOpen, files.folder == folder { files.refresh() }
        }
    }

    /// The same over the direct link (into Download/Nearside; the phone says it got them).
    private func sendDirect(_ urls: [URL]) {
        let jobs = urls.map { url in (url, Transfer(id: UUID(), name: url.lastPathComponent, direction: .toPhone, status: .inProgress)) }
        for (_, transfer) in jobs { addTransfer(transfer) }
        Task {
            for (url, transfer) in jobs {
                var isDirectory: ObjCBool = false
                guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory), !isDirectory.boolValue else {
                    setStatus(transfer.id, .failed("Folders can't be sent yet"))
                    continue
                }
                if let name = await direct.push(url) {
                    setStatus(transfer.id, .done(nil))
                    channel.send(["t": "file-received", "name": name])
                } else {
                    setStatus(transfer.id, .failed("Couldn't send it to the phone."))
                }
            }
        }
    }

    /// Copies a phone file to `local`, over whichever link is in use; false if it couldn't.
    private func pull(_ remote: String, to local: URL) async -> Bool {
        if connectionMode == .direct { return await direct.pull(remote, to: local) }
        guard let serial = adbSerial else { return false }
        return await Task.detached(operation: { Adb.pull(serial, remote: remote, to: local) }).value
    }

    private var canPull: Bool { state == .connected && (connectionMode == .direct || adbSerial != nil) }

    /// Files dropped on a phone-app window: pushed (shown as transfers), then shared to the app in it.
    public func shareFiles(_ urls: [URL], into session: PhoneAppSession) {
        guard state == .connected, let serial = adbSerial else { return }
        let jobs = urls.map { url in (url, Transfer(id: UUID(), name: url.lastPathComponent, direction: .toPhone, status: .inProgress)) }
        for (_, transfer) in jobs { addTransfer(transfer) }
        Task {
            var names: [String] = []
            for (url, transfer) in jobs {
                var isDirectory: ObjCBool = false
                guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory), !isDirectory.boolValue else {
                    setStatus(transfer.id, .failed("Folders can't be sent yet"))
                    continue
                }
                switch await Task.detached(operation: { Adb.push(serial, file: url, to: Adb.appShareFolder) }).value {
                case .success(let name):
                    setStatus(transfer.id, .done(nil))
                    names.append(name)
                case .failure(let error):
                    setStatus(transfer.id, .failed(Self.friendly(error.message)))
                }
            }
            if !names.isEmpty { session.share(names) }
        }
    }

    /// The app in a window couldn't take dropped files: (package, whether it takes that kind at all).
    public var onShareFailed: ((String, Bool) -> Void)?

    /// The phone shared a file with us: pull it into ~/Downloads.
    private func receiveFile(_ message: [String: Any]) {
        // Staged by the helper, or by the phone app itself over the direct link.
        guard let id = message["id"] as? String, let remote = message["path"] as? String, canPull,
              remote.hasPrefix(connectionMode == .direct ? "outbox/" : "/data/local/tmp/nearside-out/") else { return }
        let name = FileNames.safe(message["name"] as? String ?? "file")
        let transfer = Transfer(id: UUID(), name: name, direction: .toMac, status: .inProgress)
        addTransfer(transfer)
        let downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        let destination = FileNames.unique(name, in: downloads)
        let phone = phoneName
        Task {
            let outcome = await pullMarked(remote, to: destination)
            channel.send(["t": "file-pulled", "id": id]) // the phone can delete its staged copy
            if let failure = outcome { setStatus(transfer.id, .failed(failure)); return }
            setStatus(transfer.id, .done(destination))
            notifications.showLocal(id: Self.fileNotificationPrefix + destination.path,
                                    title: "Received \(destination.lastPathComponent)",
                                    body: "From your \(phone) · in Downloads. Click to show it.")
        }
    }

    /// Marks a received file as downloaded, so the system checks it before anything in it can run
    /// (any app on the phone could have sent it). Only ever called on a file under a temporary,
    /// non-runnable name, which is deleted if marking fails.
    nonisolated static func quarantine(_ url: URL) -> Bool {
        if Platforms.current.markDownloaded(url) { return true }
        try? FileManager.default.removeItem(at: url)
        return false
    }

    /// Pulls a phone file to `destination`: under a temporary name first, marked as downloaded,
    /// and only then given its real name, so the real name never exists unmarked. nil when it
    /// worked, else why not.
    private func pullMarked(_ remote: String, to destination: URL) async -> String? {
        let partial = destination.deletingLastPathComponent().appendingPathComponent(".partial-\(UUID().uuidString)")
        guard await pull(remote, to: partial) else {
            try? FileManager.default.removeItem(at: partial)
            return "Couldn't copy it from the phone."
        }
        guard Self.quarantine(partial) else { return "Couldn't mark it as downloaded, so it wasn't kept." }
        do {
            try FileManager.default.moveItem(at: partial, to: destination)
            return nil
        } catch {
            try? FileManager.default.removeItem(at: partial)
            return "Couldn't save it in Downloads."
        }
    }

    public func dismissTransfer(_ id: UUID) {
        transfers.removeAll { $0.id == id }
    }

    private func addTransfer(_ transfer: Transfer) {
        transfers.insert(transfer, at: 0)
        if transfers.count > 20 { transfers.removeLast(transfers.count - 20) }
    }

    private func setStatus(_ id: UUID, _ status: Transfer.Status) {
        if let i = transfers.firstIndex(where: { $0.id == id }) { transfers[i].status = status }
    }

    // MARK: Photos

    private var photoAccessWanted: Bool { recentPhotos || screenshotsToMac }

    /// The phone app may read photos while the strip or screenshot hand-off needs them.
    private func applyPhotoAccess() {
        let allowed = photoAccessWanted
        guard state == .connected, let serial = adbSerial else { return }
        Task {
            _ = await onPhone(serial: serial, stillWanted: { [weak self] in self?.photoAccessWanted == allowed }) {
                Adb.setPhotoAccess(serial, allowed: allowed) ? true : nil
            }
        }
    }

    /// Pulls a phone photo into a cache folder (for a drag or a preview). The files are the
    /// user's own photos, so they're kept out of Downloads until the user drops one somewhere.
    public func fetchPhoto(_ photo: PhonePhoto) async -> URL? {
        await fetch(remote: photo.path, name: photo.name, key: String(photo.id))
    }

    /// The same for a file in the phone's Download or Documents (the Files window). A file
    /// changed on the phone since is pulled again.
    public func fetchFile(_ file: PhoneFile) async -> URL? {
        let version = "\(file.path)|\(file.size)|\(file.modified.timeIntervalSince1970)"
        let key: String
        if let known = fileKeys[version] { key = known } else { key = "file-\(fileKeys.count + 1)"; fileKeys[version] = key }
        return await fetch(remote: file.path, name: file.name, key: key)
    }

    @ObservationIgnored private var fileKeys: [String: String] = [:]

    /// Pulls `remote` into the cache under its own folder (`key`), or finds it there.
    private func fetch(remote: String, name: String, key: String) async -> URL? {
        guard canPull else { return nil }
        if let running = photoFetches[key] { return await running.value } // a drag and a click at once
        let folder = Self.photoCache.appendingPathComponent(key, isDirectory: true)
        let local = folder.appendingPathComponent(FileNames.safe(name))
        if FileManager.default.fileExists(atPath: local.path) { return local }
        let fetch = Task<URL?, Never> {
            // Pulled under a temporary name and quarantined before it gets its real one, so
            // nothing can open it unmarked.
            let partial = folder.appendingPathComponent(".partial-\(UUID().uuidString)")
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            let used = Native.current()
            var pulled = await self.pull(remote, to: partial)
            // The connection had died quietly (the phone's Wi-Fi asleep, a network change) and
            // the app still looked connected: once it's back, once more, so a drag still delivers.
            if !pulled, self.connectionMode != .direct, used.map({ !$0.isAlive }) ?? true, await self.reconnected(within: 15) {
                pulled = await self.pull(remote, to: partial)
            }
            guard pulled else {
                try? FileManager.default.removeItem(at: partial)
                return nil
            }
            guard Self.quarantine(partial) else { return nil }
            do {
                try FileManager.default.moveItem(at: partial, to: local)
            } catch {
                try? FileManager.default.removeItem(at: partial)
                return FileManager.default.fileExists(atPath: local.path) ? local : nil
            }
            return local
        }
        photoFetches[key] = fetch
        defer { photoFetches[key] = nil }
        return await fetch.value
    }

    @ObservationIgnored private var photoFetches: [String: Task<URL?, Never>] = [:]

    /// Waits for a live connection to the phone again, up to `seconds`.
    private func reconnected(within seconds: Double) async -> Bool {
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if state == .connected, Native.current() != nil { return true }
            try? await Task.sleep(for: .milliseconds(500))
        }
        return false
    }

    /// Emptied at launch: only what the user drags out of it is kept (in their own folders).
    nonisolated static let photoCache = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
        .appendingPathComponent(Flavor.isDev ? "dev.nearside.mac.dev/Photos" : "dev.nearside.mac/Photos", isDirectory: true)

    /// A screenshot just taken on the phone: into Downloads, like a file sent to the Mac.
    private func receiveScreenshot(_ photo: PhonePhoto) {
        guard screenshotsToMac, canPull else { return }
        let transfer = Transfer(id: UUID(), name: photo.name, direction: .toMac, status: .inProgress)
        addTransfer(transfer)
        let downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        let destination = FileNames.unique(FileNames.safe(photo.name), in: downloads)
        let remote = photo.path, phone = phoneName
        Task {
            if let failure = await pullMarked(remote, to: destination) {
                setStatus(transfer.id, .failed(failure))
                return
            }
            setStatus(transfer.id, .done(destination))
            channel.send(["t": "screenshot-sent", "name": destination.lastPathComponent]) // the phone says so too
            notifications.showLocal(id: Self.fileNotificationPrefix + destination.path,
                                    title: "Screenshot from your \(phone)",
                                    body: "\(destination.lastPathComponent) · in Downloads. Click to show it.")
        }
    }

    /// A screenshot just taken on this Mac: to the phone's Pictures/Nearside.
    private func sendScreenshot(_ url: URL) {
        guard screenshotsToPhone, state == .connected, connectionMode == .direct || adbSerial != nil else { return }
        let transfer = Transfer(id: UUID(), name: url.lastPathComponent, direction: .toPhone, status: .inProgress)
        addTransfer(transfer)
        let phone = phoneName, serial = adbSerial, direct = connectionMode == .direct
        Task {
            let pushed: Result<String, Adb.PushError>
            if direct {
                pushed = await self.direct.push(url, folder: "Pictures/Nearside").map { .success($0) } ?? .failure(Adb.PushError(message: "Couldn't send it to the phone."))
            } else {
                pushed = await Task.detached(operation: { Adb.push(serial!, file: url, to: Adb.phoneScreenshots) }).value
            }
            switch pushed {
            case .success(let name):
                setStatus(transfer.id, .done(nil))
                channel.send(["t": "screenshot-received", "name": name]) // the phone shows it, and opens it on a tap
                notifications.showLocal(id: Self.fileNotificationPrefix + url.path,
                                        title: "Screenshot sent to your \(phone)",
                                        body: "\(name) · in Pictures/Nearside on the phone.")
            case .failure(let error): setStatus(transfer.id, .failed(Self.friendly(error.message)))
            }
        }
    }

    /// Makes the phone app's SMS/contacts permissions match the setting (on every connect).
    private func applySmsAccess() {
        let allowed = textMessages
        guard state == .connected, let serial = adbSerial else { return }
        let open = messages.isOpen
        Task {
            let done = await onPhone(serial: serial, stillWanted: { [weak self] in self?.textMessages == allowed }) {
                Adb.setSmsAccess(serial, allowed: allowed) ? true : nil
            }
            if done == true, allowed && open { messages.refresh() }
        }
    }

    /// Makes the phone's notification access match the setting (idempotent, so it's simply
    /// re-applied on every connect; that also covers phones set up before this feature).
    private func applyNotificationAccess() {
        let allowed = mirrorNotifications
        if allowed { notifications.activate() }
        guard state == .connected, let serial = adbSerial else { return }
        Task {
            _ = await onPhone(serial: serial, stillWanted: { [weak self] in self?.mirrorNotifications == allowed }) {
                Adb.setNotificationAccess(serial, allowed: allowed) ? true : nil
            }
        }
    }

    /// The last clip from the phone and when: this computer's clipboard reporting it back right
    /// after is our own write, not a copy, and isn't sent back.
    @ObservationIgnored private var receivedClip: (text: String, at: Date)?

    private func macCopied(_ text: String) {
        // Nothing is kept while the phone isn't connected (the panel shows no history then), or
        // while clipboard sync is off.
        guard state == .connected, clipboardSync, !demoContent else { return }
        if let received = receivedClip, received.text == text, Date().timeIntervalSince(received.at) < 3 {
            if sharedPhone == true { sharingLog.notice("not sending back the clip just received") }
            return
        }
        history.add(text, source: .mac)
        persist()
        if state == .connected {
            channel.send(["t": "clip", "text": text, "ts": Int64(Date().timeIntervalSince1970 * 1000)])
        }
    }

    // MARK: User actions

    /// Puts a history item back on both clipboards.
    public func use(_ item: ClipItem) {
        pasteboard.write(item.text)
        if state == .connected {
            channel.send(["t": "clip", "text": item.text, "ts": Int64(Date().timeIntervalSince1970 * 1000)])
        }
        history.promote(id: item.id)
        unseenIDs.remove(item.id)
        persist()
    }

    public func delete(_ item: ClipItem) {
        history.remove(id: item.id)
        unseenIDs.remove(item.id)
        persist()
    }

    public func clearHistory() {
        history.clear()
        unseenIDs.removeAll()
        persist()
    }

    public func markAllSeen() {
        unseenIDs.removeAll()
    }

    /// Only ever changed by an explicit choice in the wizard or Settings.
    public func setClipboardToastHidden(_ hidden: Bool) {
        guard state == .connected, let serial = adbSerial else { return }
        Task {
            if await Task.detached(operation: { Adb.setClipboardToastHidden(serial, hidden) }).value {
                clipboardToastHidden = hidden
            }
        }
    }

    /// Forget the phone and show the setup flow again.
    public func resetSetup() {
        defaults.set(false, forKey: "setupComplete")
        saveSettingsNow()
        pinnedSerial = nil
        Native.pinnedKey = nil
        link.disconnect()
        direct.disconnect()
        directPhoneKey = nil
        connectionMode = .wirelessDebugging
        defaults.removeObject(forKey: "connectionMode")
        Task.detached { Native.disconnect() }
        setupSteps = []
        pairedPhone = nil
        // The old phone's notifications go with it (the disconnect's cleanup only runs while connected).
        notifications.removeAll(); phoneNotifications = []
        snooze.forgetHeld()
        state = .needsSetup
        awayCheck?.cancel()
        phoneAway = true
    }

    private func persist() {
        guard !demoContent else { return } // sample clips never replace the saved history
        defaults.set(history.limit, forKey: "historyLimit")
        saveSettingsNow()
        try? history.save(to: Paths.history)
    }

    // MARK: Setup

    /// The QR code currently offered for "Pair device with QR code"; nil when not listening.
    public private(set) var qrPairing: QRPairing?
    private var qrTask: Task<Void, Never>?
    private var networkTask: Task<Void, Never>?
    /// Goes up each time the network changes while the setup screen is up.
    private var setupNetworkChanges = 0
    /// Its value when the setup that's running started.
    private var setupStartedAt = 0

    /// Shows a QR code and waits for the phone to scan it, then runs the full setup.
    /// A failed attempt gets a fresh code (each one works once). Runs until stopped or set up.
    public func startQRPairing() {
        guard qrTask == nil else { return }
        qrPairing = QRPairing.random()
        qrTask = Task {
            while !Task.isCancelled, state == .needsSetup {
                if !isPairing, let session = qrPairing,
                   let address = await Task.detached(operation: { Adb.pairingEndpoint(named: session.name) }).value,
                   !Task.isCancelled {
                    await runSetup(hostPort: address, code: session.password)
                    if state == .needsSetup { qrPairing = QRPairing.random() }
                }
                try? await Task.sleep(for: .seconds(1))
            }
            qrTask = nil
            qrPairing = nil
        }
        // Moving to another Wi-Fi during setup (often to the phone's) starts it again there.
        networkTask = Task {
            var network = await Task.detached { Native.localNetwork() }.value
            while !Task.isCancelled, state == .needsSetup {
                try? await Task.sleep(for: .seconds(2))
                let now = await Task.detached { Native.localNetwork() }.value
                guard now != network, !Task.isCancelled else { continue }
                defer { network = now }
                guard network != nil, now != nil else { continue } // offline for a moment: same code
                networkChangedDuringSetup()
            }
            networkTask = nil
        }
    }

    public func stopQRPairing() {
        qrTask?.cancel()
        qrTask = nil
        networkTask?.cancel()
        networkTask = nil
        qrPairing = nil
    }

    /// A new network: a new code, and a setup in progress stops (its connection was on the old
    /// network) so the next scan starts it again on this one.
    private func networkChangedDuringSetup() {
        setupNetworkChanges += 1
        setupLog.notice("the network changed during setup; starting again")
        if isPairing {
            // A connection from the old network fails now instead of when TCP gives up on it.
            Task.detached { _ = Native.dropIfNetworkChanged() }
        } else {
            setupSteps = []
            if qrTask != nil { qrPairing = QRPairing.random() }
        }
    }

    /// One-time setup from the phone's "Pair device with pairing code" screen.
    public func pair(hostPort: String, code: String) {
        guard !isPairing else { return }
        Task { await runSetup(hostPort: hostPort, code: code) }
    }

    private func runSetup(hostPort: String, code: String) async {
        guard !isPairing else { return }
        isPairing = true
        setupStartedAt = setupNetworkChanges
        link.disconnect()
        // Forget the old pairing first, so a failed attempt can't leave a half-paired state.
        defaults.set(false, forKey: "setupComplete")
        pinnedSerial = nil
        Native.pinnedKey = nil
        await Task.detached { Native.disconnect() }.value
        let titles = [
            "Pair with your phone",
            "Connect over Wi-Fi",
            "Install Nearside on the phone",
            "Grant background permissions",
            "Start clipboard sync",
        ]
        setupSteps = titles.enumerated().map { SetupStep(id: $0.offset, title: $0.element, status: .pending) }
        pairedPhone = nil
        defer { isPairing = false }

        // Pairing tells us the phone's hardware serial; from here on only that phone is used.
        setupSteps[0].status = .running
        let host = hostPort.trimmingCharacters(in: .whitespaces)
        let pin = code.trimmingCharacters(in: .whitespaces)
        switch await Task.detached(operation: { Adb.pair(hostPort: host, code: pin) }).value {
        case .success(let paired):
            setupSteps[0].status = .done
            pinnedSerial = paired.serial
            pairedPhone = PairedPhone(serial: paired.serial, host: paired.host)
            await finishSetup(from: 1)
        case .failure(let error):
            failStep(0, error.message)
        }
    }

    /// The phone this setup paired with, and the address the pairing reached: the steps after
    /// pairing can be run again without a new code (the phone already trusts this computer).
    private struct PairedPhone { let serial: String; let host: String }
    private var pairedPhone: PairedPhone?

    /// The step setup stopped at, if it can pick up there ("Try Again"); nil when it needs a
    /// new code: it failed at pairing, the Wi-Fi changed since, or it failed while pinning the
    /// phone's key. The key is only ever pinned seconds after a code-checked pairing, so that
    /// step never runs again without a fresh pairing.
    public var resumableSetupStep: Int? {
        guard !isPairing, state == .needsSetup, pairedPhone != nil, setupNetworkChanges == setupStartedAt,
              let failed = setupSteps.firstIndex(where: { if case .failed = $0.status { true } else { false } }),
              failed > 1 else { return nil }
        return failed
    }

    /// "Try Again" after a setup step failed: runs it and the rest again.
    public func resumeSetup() {
        guard let first = resumableSetupStep else { return }
        isPairing = true
        for index in first..<setupSteps.count { setupSteps[index].status = .pending }
        Task {
            defer { isPairing = false }
            await finishSetup(from: first)
        }
    }

    /// Setup's steps after pairing, from `first`. Each one that fails is tried once more
    /// before it's shown as failed: the phone is often slow just after pairing.
    private func finishSetup(from first: Int) async {
        guard let paired = pairedPhone else { return }
        let phoneSerial = paired.serial, pairedHost = paired.host
        let apkPath = apkURL?.path

        if first <= 1 {
            guard await runStep(1, {
                // Pin the phone's connection key now, seconds after the code-checked pairing.
                switch Native.pinAfterPairing(serial: phoneSerial, at: pairedHost, wait: 30) {
                case .pinned: return nil
                case .conflict: return "More than one device on this network claims to be your phone. For your safety, nothing was trusted. Try again on a network you trust."
                case .notFound: return "Paired, but couldn't connect. Keep Wireless debugging open on the phone and try again."
                }
            }) else { return }
        }

        if first <= 2 {
            guard await runStep(2, tries: 2, {
                guard let apkPath else { return "Nearside's copy of the phone app is missing (reinstall Nearside)." }
                guard Adb.ensureConnected(pinned: phoneSerial, wait: 15) != nil else { return "Lost the connection to the phone." }
                let r = Adb.install(URL(fileURLWithPath: apkPath))
                return r.ok ? nil : Self.friendly(r.out)
            }) else { return }
        }

        if first <= 3 {
            guard await runStep(3, tries: 2, {
                guard let serial = Adb.ensureConnected(pinned: phoneSerial, wait: 15) else { return "Lost the connection to the phone." }
                Adb.grantBackground(serial)
                return nil
            }) else { return }
        }

        setupSteps[4].status = .running
        var result = await Task.detached { Adb.prepareHelper(pinned: phoneSerial) }.value
        if case .failure = result {
            try? await Task.sleep(for: .seconds(3))
            result = await Task.detached { Adb.prepareHelper(pinned: phoneSerial) }.value
        }
        guard case .success(let phone) = result else {
            failStep(4, "The clipboard helper didn't start. Make sure Wireless debugging is still on.")
            return
        }
        setupSteps[4].status = .done
        pairedPhone = nil
        defaults.set(true, forKey: "setupComplete")
        saveSettingsNow()
        state = .searching
        adopt(phone)
        link.connect()
    }

    /// Runs one setup step off the main thread, up to `tries` times 3 s apart. `work` returns
    /// nil on success, else an error message.
    private func runStep(_ index: Int, tries: Int = 1, _ work: @escaping @Sendable () -> String?) async -> Bool {
        setupSteps[index].status = .running
        for attempt in 1...tries {
            guard let error = await Task.detached(operation: work).value else {
                setupSteps[index].status = .done
                return true
            }
            if attempt == tries || setupNetworkChanges != setupStartedAt {
                failStep(index, error)
                return false
            }
            setupLog.notice("setup step \"\(setupSteps[index].title)\" failed (\(error)); trying again")
            try? await Task.sleep(for: .seconds(3))
        }
        return false
    }

    /// Shows a setup step's error, and keeps it in the log: without it, a failed setup leaves no trace.
    private func failStep(_ index: Int, _ message: String) {
        let message = setupNetworkChanges != setupStartedAt
            ? "The Wi-Fi changed, so setup stopped. Scan the new code, or type a new pairing code, to start again on this Wi-Fi."
            : message
        setupSteps[index].status = .failed(message)
        setupLog.notice("setup step \"\(setupSteps[index].title)\" failed: \(message)")
    }

    nonisolated private static func friendly(_ adbOutput: String) -> String {
        if adbOutput.contains("Wrong password") || adbOutput.contains("failed to pair") {
            return "The pairing code didn't work. Codes expire quickly; tap \"Pair device with pairing code\" again for a new one."
        }
        if adbOutput.contains("Connection refused") || adbOutput.contains("cannot connect") {
            return "Couldn't reach the phone. Check the IP address and port, and that both devices are on the same Wi-Fi."
        }
        return adbOutput.isEmpty ? "Something went wrong." : adbOutput
    }
}
