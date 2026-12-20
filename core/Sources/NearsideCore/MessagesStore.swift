import Foundation
import Observation

/// Text conversations for the Messages window (SMS, and MMS pictures and groups to read),
/// fetched from the phone on demand (nothing is stored on the Mac). See SmsBridge.kt for the
/// phone side of the protocol.
@MainActor
@Observable
public final class MessagesStore {
    public struct Thread: Identifiable, Equatable, Sendable {
        public let id: Int64
        public let address: String
        public let name: String?
        public let snippet: String
        public let date: Date
        public let outgoing: Bool
        public let unread: Int
        /// Everyone but you, in a group conversation (MMS); empty for one person.
        public let members: [Member]
        public var title: String { name ?? address }
        /// Replies to a group go from the phone (sending MMS from here isn't supported).
        public var isGroup: Bool { members.count > 1 }
    }

    public struct Member: Equatable, Sendable {
        public let address: String
        public let name: String?
        public var title: String { name ?? address }
    }

    public struct Message: Identifiable, Equatable, Sendable {
        public let id: Int64
        public let body: String
        public let date: Date
        public let outgoing: Bool
        public let failed: Bool
        public let pending: Bool
        /// An MMS's pictures (part ids: `image(_:)` loads a preview, `savePicture` the picture).
        public let images: [Int64]
        /// Other attachments (video, audio, contact cards): opened on the phone.
        public let otherAttachments: Int
        /// Who sent it, in a group (their name, else their number).
        public let sender: String?

        public init(id: Int64, body: String, date: Date, outgoing: Bool, failed: Bool, pending: Bool,
                    images: [Int64] = [], otherAttachments: Int = 0, sender: String? = nil) {
            self.id = id
            self.body = body
            self.date = date
            self.outgoing = outgoing
            self.failed = failed
            self.pending = pending
            self.images = images
            self.otherAttachments = otherAttachments
            self.sender = sender
        }
    }

    /// Picture previews (JPEG) by part id; kept while the window is.
    public private(set) var images: [Int64: Data] = [:]
    /// Previews still to ask for, in order, and the one the phone is making now: one at a time,
    /// so the newest (at the bottom, where you look) don't wait behind a burst of older ones.
    @ObservationIgnored private var imageQueue: [Int64] = []
    @ObservationIgnored private var imageInFlight: (part: Int64, since: Date)?

    /// A picture's preview; nil until it's here (it's queued if it wasn't already).
    public func image(_ part: Int64) -> Data? {
        if let data = images[part] { return data }
        if imageInFlight?.part != part, !imageQueue.contains(part), images.count < 300 {
            imageQueue.append(part)
            DispatchQueue.main.async { [weak self] in self?.nextImage() } // not while a view draws
        }
        return nil
    }

    /// A conversation's pictures go first in the queue, newest first.
    private func queueImages(of messages: [Message]) {
        let parts = messages.reversed().flatMap(\.images).filter { images[$0] == nil && imageInFlight?.part != $0 }
        imageQueue = parts + imageQueue.filter { !parts.contains($0) }
        nextImage()
    }

    private func nextImage() {
        // A reply that never came (the phone went away mid-way) doesn't hold up the rest.
        if let busy = imageInFlight, Date().timeIntervalSince(busy.since) < 15 { return }
        imageInFlight = nil
        while let part = imageQueue.first {
            imageQueue.removeFirst()
            guard images[part] == nil else { continue }
            imageInFlight = (part, Date())
            request(["t": "sms-image", "part": part])
            return
        }
    }

    /// The full picture into Downloads (it arrives as a received file).
    public func savePicture(_ part: Int64) {
        request(["t": "sms-save", "part": part])
    }

    public private(set) var threads: [Thread] = []
    public private(set) var messages: [Int64: [Message]] = [:]
    public private(set) var loaded = false
    /// Why there's nothing to show (no permission, phone error), if so.
    public private(set) var problem: String?
    public private(set) var sendError: String?

    /// The conversation shown on the right; loading it fetches its messages.
    public var selected: Int64? {
        didSet {
            if let selected, selected != oldValue {
                loadThread(selected)
                markSelectedReadIfSeen()
            }
        }
    }

    /// True while the window is in front: only then is the open conversation "seen" and
    /// marked read on the phone.
    public var isActive = false {
        didSet { if isActive { markSelectedReadIfSeen() } }
    }
    private var markingRead: Set<Int64> = []

    /// True while the window is open: only then do phone-side changes trigger a refresh.
    public var isOpen = false {
        didSet { if isOpen && !oldValue { refresh() } }
    }

    var transport: (([String: Any]) -> Void)?
    @ObservationIgnored private var nextRequest = 0
    /// Number we just texted from "New Message", to select its conversation once it appears.
    private var pendingAddress: String?

    public func refresh() {
        request(["t": "sms-threads"])
        if let selected { loadThread(selected) }
    }

    public func send(_ text: String, to address: String) {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, !address.isEmpty else { return }
        if let thread = selected, threads.first(where: { $0.id == thread })?.isGroup == true { return } // from the phone
        sendError = nil
        // Show it straight away; the phone's "changed" signal then brings the real one.
        if let thread = selected, threads.first(where: { $0.id == thread })?.address == address {
            messages[thread, default: []].append(Message(id: -Int64(nextRequest + 1), body: text, date: Date(),
                                                         outgoing: true, failed: false, pending: true))
        } else {
            pendingAddress = address
        }
        request(["t": "sms-send", "address": address, "text": text])
    }

    private func markSelectedReadIfSeen() {
        guard isActive, let selected, !markingRead.contains(selected),
              let thread = threads.first(where: { $0.id == selected }), thread.unread > 0 else { return }
        markingRead.insert(selected)
        request(["t": "sms-read", "thread": selected])
    }

    func reset() {
        threads = []
        messages = [:]
        images = [:]
        imageQueue = []
        imageInFlight = nil
        loaded = false
        problem = nil
        selected = nil
    }

    private func loadThread(_ thread: Int64) {
        request(["t": "sms-thread", "thread": thread])
    }

    private func request(_ message: [String: Any]) {
        nextRequest += 1
        var message = message
        message["req"] = nextRequest
        transport?(message)
    }

    func handle(_ message: [String: Any]) {
        switch message["t"] as? String {
        case "sms-threads":
            threads = (message["threads"] as? [[String: Any]] ?? []).compactMap(Self.thread)
            loaded = true
            problem = nil
            markSelectedReadIfSeen() // a new text in the conversation you're looking at
            if let address = pendingAddress,
               let match = threads.first(where: { Self.sameNumber($0.address, address) }) {
                pendingAddress = nil
                selected = match.id
            }
        case "sms-thread":
            guard let thread = (message["thread"] as? NSNumber)?.int64Value else { return }
            let list = (message["messages"] as? [[String: Any]] ?? []).compactMap(Self.message)
            messages[thread] = list
            if thread == selected { queueImages(of: list) }
        case "sms-sent":
            if message["ok"] as? Bool != true {
                sendError = message["error"] as? String == "permission"
                    ? "Nearside isn't allowed to send texts. Turn on Text messages in Settings."
                    : "The phone couldn't send it."
                if let selected { loadThread(selected) } // drop the optimistic bubble
            }
        case "sms-image":
            guard let part = (message["part"] as? NSNumber)?.int64Value else { return }
            if imageInFlight?.part == part { imageInFlight = nil }
            if let data = (message["jpeg"] as? String).flatMap({ Data(base64Encoded: $0) }), data.count <= 1_000_000 {
                images[part] = data
            }
            nextImage()
        case "sms-saved":
            if message["ok"] as? Bool != true { sendError = "The phone couldn't send the picture." }
        case "sms-read":
            if let thread = (message["thread"] as? NSNumber)?.int64Value { markingRead.remove(thread) }
        case "sms-changed":
            if isOpen { refresh() }
        case "sms-error":
            loaded = true
            problem = message["reason"] as? String == "permission"
                ? "Nearside isn't allowed to read texts on your phone. Turn on Text messages in Settings."
                : "The phone couldn't load your texts."
        default:
            break
        }
    }

    nonisolated static func thread(_ json: [String: Any]) -> Thread? {
        guard let id = (json["thread"] as? NSNumber)?.int64Value else { return nil }
        return Thread(id: id,
                      address: json["address"] as? String ?? "",
                      name: (json["name"] as? String).flatMap { $0.isEmpty ? nil : $0 },
                      snippet: json["snippet"] as? String ?? "",
                      date: Date(timeIntervalSince1970: ((json["date"] as? NSNumber)?.doubleValue ?? 0) / 1000),
                      outgoing: json["out"] as? Bool ?? false,
                      unread: (json["unread"] as? NSNumber)?.intValue ?? 0,
                      members: (json["members"] as? [[String: Any]] ?? []).prefix(50).map {
                          Member(address: $0["address"] as? String ?? "",
                                 name: ($0["name"] as? String).flatMap { $0.isEmpty ? nil : $0 })
                      })
    }

    nonisolated static func message(_ json: [String: Any]) -> Message? {
        guard let id = (json["id"] as? NSNumber)?.int64Value else { return nil }
        return Message(id: id,
                       body: json["body"] as? String ?? "",
                       date: Date(timeIntervalSince1970: ((json["date"] as? NSNumber)?.doubleValue ?? 0) / 1000),
                       outgoing: json["out"] as? Bool ?? false,
                       failed: json["failed"] as? Bool ?? false,
                       pending: json["pending"] as? Bool ?? false,
                       images: (json["images"] as? [NSNumber] ?? []).prefix(20).map(\.int64Value),
                       otherAttachments: (json["other"] as? NSNumber)?.intValue ?? 0,
                       sender: ((json["fromName"] as? String) ?? (json["from"] as? String)).flatMap { $0.isEmpty ? nil : $0 })
    }

    /// Where each bubble sits in a run of messages, Messages-style: same side (and sender), same day, at most
    /// `gap` seconds apart. `header` marks where a date/time heading goes (new day, or a pause
    /// of over an hour).
    public struct Layout: Equatable, Sendable {
        public let first: Bool
        public let last: Bool
        public let header: Bool
    }

    nonisolated public static func layout(_ messages: [Message], gap: TimeInterval = 120,
                                          calendar: Calendar = .current) -> [Layout] {
        func joined(_ a: Message, _ b: Message) -> Bool {
            a.outgoing == b.outgoing && a.sender == b.sender && calendar.isDate(a.date, inSameDayAs: b.date)
                && b.date.timeIntervalSince(a.date) <= gap
        }
        func header(_ i: Int) -> Bool {
            guard i > 0 else { return true }
            let previous = messages[i - 1].date, date = messages[i].date
            return !calendar.isDate(previous, inSameDayAs: date) || date.timeIntervalSince(previous) > 3600
        }
        return messages.indices.map { i in
            Layout(first: i == 0 || header(i) || !joined(messages[i - 1], messages[i]),
                   last: i == messages.count - 1 || header(i + 1) || !joined(messages[i], messages[i + 1]),
                   header: header(i))
        }
    }

    /// "+45 12 34 56 78" and "12345678" are the same number (compares the last 8 digits).
    nonisolated public static func sameNumber(_ a: String, _ b: String) -> Bool {
        let da = a.filter(\.isNumber), db = b.filter(\.isNumber)
        guard !da.isEmpty, !db.isEmpty else { return a == b }
        return da.suffix(8) == db.suffix(8)
    }
}
