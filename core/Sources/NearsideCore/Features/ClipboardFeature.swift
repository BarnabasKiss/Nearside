import Foundation
import Observation

/// The clipboard both ways, and its history (the panel's Clipboard tab). Its message is "clip":
/// something copied on the phone. What's copied here goes to the phone as "clip" too. Nothing is
/// kept while the phone isn't connected or while it's off.
@MainActor @Observable
final class ClipboardFeature: Feature {
    let featureID = FeatureID.clipboard
    let messageTypes: Set<String> = ["clip"]

    private(set) var history: ClipHistory
    /// Phone clips that arrived since the panel was last opened.
    private(set) var unseenIDs: Set<UUID> = []
    /// Copies cross between the devices and are kept in the history.
    var isOn: Bool {
        didSet { defaults.set(isOn, forKey: "clipboardSync") }
    }
    var limit: Int {
        get { history.limit }
        set { history.limit = newValue; persist() }
    }

    /// The last clip from the phone and when: this computer's clipboard reporting it back right
    /// after is our own write, not a copy, and isn't sent back.
    @ObservationIgnored private var received: (text: String, at: Date)?
    /// Sample clips (pictures): nothing is saved, and the phone's don't replace them.
    @ObservationIgnored private(set) var demo = false
    @ObservationIgnored private var pasteboard: (any Clipboard)?
    @ObservationIgnored private let defaults: UserDefaults

    @ObservationIgnored var isConnected: () -> Bool = { false }
    @ObservationIgnored var send: ([String: Any]) -> Void = { _ in }
    /// Each clip that arrives from the phone (the arrival card).
    @ObservationIgnored var onArrival: ((ClipItem) -> Void)?
    /// A line for the shared-phone log (only while the phone is shared).
    @ObservationIgnored var logShared: (String) -> Void = { _ in }

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isOn = defaults.object(forKey: "clipboardSync") as? Bool ?? true
        history = ClipHistory.load(from: Paths.history, limit: defaults.object(forKey: "historyLimit") as? Int ?? 200)
    }

    /// Starts watching this computer's clipboard.
    func start() {
        let board = Platforms.current.makeClipboard { [weak self] text in self?.copiedHere(text) }
        pasteboard = board
        board.start()
    }

    func receive(_ message: [String: Any]) {
        guard isConnected(), isOn, !demo, let text = message["text"] as? String, !text.isEmpty else { return }
        // Already the newest here (the same clip again, as another computer echoes it): no new
        // item, no card.
        guard history.items.first?.text != text else {
            logShared("a clip this computer has already came again; ignored")
            return
        }
        arrived(text)
    }

    /// Text from the phone onto this clipboard, into the history, as just arrived. Also for text
    /// shared on purpose from the phone, which arrives even with the clipboard off.
    func arrived(_ text: String) {
        received = (text, Date())
        pasteboard?.write(text)
        let item = history.add(text, source: .android)
        unseenIDs.insert(item.id)
        persist()
        onArrival?(item)
    }

    private func copiedHere(_ text: String) {
        guard isConnected(), isOn, !demo else { return }
        if let received, received.text == text, Date().timeIntervalSince(received.at) < 3 {
            logShared("not sending back the clip just received")
            return
        }
        history.add(text, source: .mac)
        persist()
        send(["t": "clip", "text": text, "ts": Int64(Date().timeIntervalSince1970 * 1000)])
    }

    /// Puts a history item back on both clipboards.
    func use(_ item: ClipItem) {
        pasteboard?.write(item.text)
        if isConnected() { send(["t": "clip", "text": item.text, "ts": Int64(Date().timeIntervalSince1970 * 1000)]) }
        history.promote(id: item.id)
        unseenIDs.remove(item.id)
        persist()
    }

    func delete(_ item: ClipItem) {
        history.remove(id: item.id)
        unseenIDs.remove(item.id)
        persist()
    }

    func clear() {
        history.clear()
        unseenIDs.removeAll()
        persist()
    }

    func markAllSeen() { unseenIDs.removeAll() }

    /// Test hook (pictures): these clips in memory only, the newest as just arrived.
    func showDemo(_ clips: [ClipItem]) {
        demo = true
        history = ClipHistory(items: clips, limit: history.limit)
        unseenIDs = Set(clips.prefix(1).map(\.id))
    }

    private func persist() {
        guard !demo else { return } // sample clips never replace the saved history
        defaults.set(history.limit, forKey: "historyLimit")
        saveSettingsNow()
        try? history.save(to: Paths.history)
    }
}
