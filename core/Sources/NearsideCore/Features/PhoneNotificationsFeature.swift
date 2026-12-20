import Foundation
import Observation

/// The phone's notifications on this computer: shown as the system's own, listed for the panel
/// and the phone window, muted for a while or per app, and dismissed on both. Its messages are
/// "notif" (one arrived or changed), "notif-active" (the keys still on the phone) and
/// "notif-removed". The engine owns the setting that turns it on, and hands it the connection.
@MainActor @Observable
final class PhoneNotificationsFeature: Feature {
    let featureID = FeatureID.notifications
    let messageTypes: Set<String> = ["notif", "notif-active", "notif-removed"]

    /// What's on the phone now, newest first; emptied while the phone isn't connected.
    private(set) var items: [PhoneNotification] = []
    /// Phone apps whose notifications this computer never shows (the phone doesn't send them).
    private(set) var mutedApps: Set<String>
    /// Apps that have sent notifications here (package → name), for Settings' list.
    private(set) var notifyingApps: [String: String]
    /// Muted for a while: what arrives meanwhile is held and shown when it ends.
    private(set) var snooze = NotificationSnooze()

    /// What each notification said when last shown (title and text), kept across reconnects: the
    /// phone sends them all again then, and one that hasn't changed comes back quietly.
    @ObservationIgnored private var shownContent: [String: String] = [:]
    /// Sample notifications (pictures) in place of the phone's, until the app quits.
    @ObservationIgnored private var demo = false

    @ObservationIgnored private let presenter: any SystemNotifications
    @ObservationIgnored private let defaults: UserDefaults
    /// The setting is on (the engine's `mirrorNotifications`).
    @ObservationIgnored var isOn: () -> Bool = { true }
    @ObservationIgnored var isConnected: () -> Bool = { false }
    @ObservationIgnored var send: ([String: Any]) -> Void = { _ in }
    /// The keys still on the phone, for the calls (a call ends with its notification).
    @ObservationIgnored var keepCalls: (Set<String>) -> Void = { _ in }

    init(presenter: any SystemNotifications, defaults: UserDefaults = .standard) {
        self.presenter = presenter
        self.defaults = defaults
        mutedApps = Set(defaults.stringArray(forKey: "mutedNotificationApps") ?? [])
        notifyingApps = defaults.dictionary(forKey: "notifyingApps") as? [String: String] ?? [:]
        if let until = defaults.object(forKey: "notificationsMutedUntil") as? Double {
            snooze = NotificationSnooze(until: Date(timeIntervalSince1970: until))
        }
    }

    func receive(_ message: [String: Any]) {
        switch message["t"] as? String {
        case "notif": arrived(message)
        case "notif-active":
            guard isOn(), !demo, let keys = message["keys"] as? [String] else { return }
            let keep = Set(keys)
            presenter.keepOnly(keep)
            keepCalls(keep)
            snooze.keepOnly(keep)
            items.removeAll { !keep.contains($0.key) }
            shownContent = shownContent.filter { keep.contains($0.key) }
        case "notif-removed":
            guard !demo, let key = message["key"] as? String else { return }
            presenter.remove(key: key)
            snooze.drop(key)
            items.removeAll { $0.key == key }
            shownContent[key] = nil
        default: break
        }
    }

    private func arrived(_ message: [String: Any]) {
        guard isOn(), !demo, let key = message["key"] as? String else { return }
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
        let note = PhoneNotification(key: key, package: package,
                                     app: message["app"] as? String ?? "Phone",
                                     title: message["title"] as? String ?? "",
                                     text: message["text"] as? String ?? "",
                                     posted: (message["when"] as? NSNumber).map { Date(timeIntervalSince1970: $0.doubleValue / 1000) } ?? Date(),
                                     actions: actions)
        items.removeAll { $0.key == key }
        items.append(note)
        items.sort { $0.posted > $1.posted }
        if snooze.isOn() {
            // An update to one shown before the mute: take the old copy down (its buttons may no
            // longer match the phone's); it's shown again when the mute ends.
            presenter.remove(key: key)
            snooze.hold(key, quiet: message["quiet"] as? Bool ?? false)
            return
        }
        let content = note.title + "\u{1}" + note.text
        let unchanged = shownContent[key] == content
        if shownContent.count >= 500, !unchanged { shownContent.removeAll() } // bounded; only costs a banner
        shownContent[key] = content
        presenter.show(key: key, package: note.package, app: note.app, title: note.title, text: note.text,
                       iconPNG: (message["icon"] as? String).flatMap { Data(base64Encoded: $0) },
                       actions: actions.map { .init(title: $0.title, isReply: $0.isReply) },
                       quiet: unchanged || message["quiet"] as? Bool ?? false)
    }

    /// The phone went away: they're cleared here, and come back (quietly) when it's back.
    func disconnected() { clear() }

    /// Takes every one down and forgets the list (turned off, the phone forgotten, or gone).
    func clear() {
        presenter.removeAll()
        items = []
        snooze.forgetHeld()
    }

    // MARK: Muting

    func setApp(_ package: String, muted: Bool) {
        guard !package.isEmpty, mutedApps.contains(package) != muted else { return }
        if muted { mutedApps.insert(package) } else { mutedApps.remove(package) }
        defaults.set(Array(mutedApps).sorted(), forKey: "mutedNotificationApps")
        if muted {
            for note in items where note.package == package {
                presenter.remove(key: note.key)
                snooze.drop(note.key)
            }
            items.removeAll { $0.package == package }
        }
        sendFilter()
    }

    /// The muted apps to the phone app (on each link; it keeps the last list it was given).
    func sendFilter() {
        guard isConnected() else { return }
        send(["t": "notif-filter", "muted": Array(mutedApps).sorted()])
    }

    var mutedUntil: Date? { snooze.isOn() ? snooze.until : nil }

    func mute(hours: Int?) {
        let until = hours.map { Date().addingTimeInterval(TimeInterval($0) * 3600) } ?? .distantFuture
        snooze.start(until: until)
        defaults.set(until.timeIntervalSince1970, forKey: "notificationsMutedUntil")
    }

    /// Ends the mute: what arrived meanwhile and is still on the phone appears now.
    func unmute() {
        defaults.removeObject(forKey: "notificationsMutedUntil")
        let waiting = snooze.end(current: items)
        guard isConnected(), isOn(), !demo else { return }
        for (note, quiet) in waiting.reversed() { // oldest first, so the newest ends on top
            presenter.show(key: note.key, package: note.package, app: note.app, title: note.title, text: note.text,
                           iconPNG: nil, actions: note.actions, quiet: quiet)
        }
    }

    /// Every few seconds: a timed mute that ran out ends.
    func tick() {
        if snooze.until != nil, !snooze.isOn() { unmute() }
    }

    // MARK: From this computer's list

    /// Dismisses one, as swiping it away on the phone would.
    func dismiss(_ key: String) {
        items.removeAll { $0.key == key }
        presenter.remove(key: key)
        snooze.drop(key)
        send(["t": "notif-dismiss", "key": key])
    }

    func dismissAll() { items.map(\.key).forEach(dismiss) }

    /// One of its buttons; `text` for a reply.
    func runAction(_ key: String, index: Int, text: String?) {
        var message: [String: Any] = ["t": "notif-action", "key": key, "i": index]
        if let text { message["text"] = text }
        send(message)
    }

    /// Test hook (pictures): these instead of the phone's, until the app quits.
    func showDemo(_ notes: [PhoneNotification]) {
        demo = true
        items = notes
    }
}
