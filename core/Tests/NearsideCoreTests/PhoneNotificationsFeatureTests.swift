import Foundation
import Testing
@testable import NearsideCore

/// What the system showed, in order.
@MainActor
private final class FakePresenter: SystemNotifications {
    var onDismiss: ((String) -> Void)?
    var onOpen: ((String) -> Void)?
    var onAction: ((String, Int, String?) -> Void)?
    var onOpenOnMac: ((String, String, String) -> Void)?
    var shown: [(key: String, quiet: Bool)] = []
    var removed: [String] = []
    var cleared = 0
    func activate() {}
    func show(key: String, package: String, app: String, title: String, text: String,
              iconPNG: Data?, actions: [PhoneNotification.Action], quiet: Bool) { shown.append((key, quiet)) }
    func showLocal(id: String, title: String, body: String, button: String?) {}
    func remove(key: String) { removed.append(key) }
    func reconcile() {}
    func keepOnly(_ keys: Set<String>) {}
    func removeAll() { cleared += 1 }
}

@MainActor
@Suite struct PhoneNotificationsFeatureTests {
    private func make() -> (PhoneNotificationsFeature, FakePresenter, [[String: Any]]) {
        let defaults = UserDefaults(suiteName: "test-\(UUID().uuidString)")!
        let presenter = FakePresenter()
        let feature = PhoneNotificationsFeature(presenter: presenter, defaults: defaults)
        feature.isConnected = { true }
        return (feature, presenter, [])
    }

    private func notif(_ key: String, pkg: String = "com.chat", title: String = "Sam", text: String = "Hi", when: Int = 1000) -> [String: Any] {
        ["t": "notif", "key": key, "pkg": pkg, "app": "Chat", "title": title, "text": text, "when": when]
    }

    @Test func aNotificationIsShownListedAndRemembered() {
        let (feature, presenter, _) = make()
        feature.receive(notif("a"))
        #expect(feature.items.map(\.key) == ["a"])
        #expect(presenter.shown.map(\.key) == ["a"])
        #expect(feature.notifyingApps["com.chat"] == "Chat")
    }

    @Test func theSameOneAgainAfterReconnectingIsQuiet() {
        let (feature, presenter, _) = make()
        feature.receive(notif("a"))
        feature.disconnected()
        #expect(feature.items.isEmpty && presenter.cleared == 1)
        feature.receive(notif("a"))
        #expect(presenter.shown.map(\.quiet) == [false, true])
    }

    @Test func aMutedAppsNotificationsAreDroppedAndItsShownOnesGo() {
        let (feature, presenter, _) = make()
        var sent: [[String: Any]] = []
        feature.send = { sent.append($0) }
        feature.receive(notif("a"))
        feature.setApp("com.chat", muted: true)
        #expect(feature.items.isEmpty && presenter.removed == ["a"])
        #expect(sent.last?["t"] as? String == "notif-filter")
        feature.receive(notif("b"))
        #expect(feature.items.isEmpty)
    }

    @Test func whileMutedTheyreHeldAndShownWhenItEnds() {
        let (feature, presenter, _) = make()
        feature.mute(hours: nil)
        feature.receive(notif("a"))
        #expect(presenter.shown.isEmpty && feature.items.count == 1)
        feature.unmute()
        #expect(presenter.shown.map(\.key) == ["a"])
    }

    @Test func onlyTheOnesStillOnThePhoneStay() {
        let (feature, _, _) = make()
        var calls: Set<String> = []
        feature.keepCalls = { calls = $0 }
        feature.receive(notif("a", when: 1))
        feature.receive(notif("b", when: 2))
        feature.receive(["t": "notif-active", "keys": ["b"]])
        #expect(feature.items.map(\.key) == ["b"] && calls == ["b"])
        feature.receive(["t": "notif-removed", "key": "b"])
        #expect(feature.items.isEmpty)
    }

    @Test func offNothingIsShown() {
        let (feature, presenter, _) = make()
        feature.isOn = { false }
        feature.receive(notif("a"))
        #expect(feature.items.isEmpty && presenter.shown.isEmpty)
    }
}
