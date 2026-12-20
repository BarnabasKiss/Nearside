import Foundation
import Observation

/// Contacts and recent calls for the Calls window, fetched from the phone while it's open (nothing
/// is stored on the computer), with contacts' pictures a batch at a time. Calls are placed through
/// `PhoneCalls.place`, with Wireless debugging only. See PhoneBook.kt for the phone side.
@MainActor
@Observable
public final class PhoneBook {
    public struct Number: Equatable, Sendable, Hashable {
        public let number: String
        /// "Mobile", "Work", or the contact's own label.
        public let label: String
    }

    public struct Contact: Identifiable, Equatable, Sendable {
        public let id: Int
        public let name: String
        public let numbers: [Number]
        public let starred: Bool
        /// The phone's id for its picture, if it has one (`photo(_:)`).
        public let photo: Int64?
    }

    public struct RecentCall: Identifiable, Equatable, Sendable {
        public enum Kind: String, Sendable { case incoming, outgoing, missed, rejected, blocked, voicemail }
        public let id: Int
        public let number: String
        public let name: String?
        public let date: Date
        /// Seconds talked (0 for a call that wasn't answered).
        public let duration: Int
        public let kind: Kind
        /// Calls in a row with the same number and kind, shown as one line.
        public var count = 1
        public var title: String { name ?? (number.isEmpty ? "Unknown caller" : number) }
        /// The contact it's from, by number (set when both lists are here).
        public var contact: Int?
    }

    public private(set) var contacts: [Contact] = []
    public private(set) var recents: [RecentCall] = []
    public private(set) var contactsLoaded = false
    public private(set) var recentsLoaded = false
    /// Why a list is empty (no permission, phone error), if so.
    public private(set) var contactsProblem: String?
    public private(set) var recentsProblem: String?
    /// Contacts' pictures (JPEG) by photo id, kept while the window is open.
    public private(set) var photos: [Int64: Data] = [:]
    @ObservationIgnored private var photoQueue: [Int64] = []
    @ObservationIgnored private var photosInFlight: Date?
    /// Contacts by the last 8 digits of each number, for recent calls' names and pictures.
    @ObservationIgnored private var byNumber: [String: Int] = [:]
    /// The phone's Nearside app is from before the Calls window.
    public internal(set) var needsNewerPhoneApp = false

    /// True while the window is open: only then is anything fetched.
    public var isOpen = false {
        didSet {
            if isOpen && !oldValue { refresh() }
            if !isOpen { photos = [:]; photoQueue = []; photosInFlight = nil }
        }
    }

    var transport: (([String: Any]) -> Void)?
    @ObservationIgnored private var nextRequest = 0

    public init() {}

    public func refresh() {
        request(["t": "phonebook-contacts"])
        request(["t": "phonebook-calls"])
    }

    func reset() {
        contacts = []
        recents = []
        contactsLoaded = false
        recentsLoaded = false
        contactsProblem = nil
        recentsProblem = nil
        photos = [:]
        photoQueue = []
        photosInFlight = nil
        byNumber = [:]
    }

    private func request(_ message: [String: Any]) {
        nextRequest += 1
        var message = message
        message["req"] = nextRequest
        transport?(message)
    }

    /// Contacts whose name or number has `query` (all of them for an empty query), starred first.
    public func search(_ query: String) -> [Contact] {
        let query = query.trimmingCharacters(in: .whitespaces)
        let list = query.isEmpty ? contacts : contacts.filter { Self.matches($0, query) }
        return list.filter(\.starred) + list.filter { !$0.starred }
    }

    nonisolated static func matches(_ contact: Contact, _ query: String) -> Bool {
        if contact.name.localizedStandardContains(query) { return true }
        let digits = query.filter(\.isNumber)
        guard digits.count >= 2, digits.count == query.filter({ !" +-()".contains($0) }).count else { return false }
        return contact.numbers.contains { $0.number.filter(\.isNumber).contains(digits) }
    }

    /// A contact's name for a number (recent calls from people saved after the call).
    public func name(for number: String) -> String? { contact(for: number)?.name }

    public func contact(for number: String) -> Contact? {
        guard let key = Self.numberKey(number), let i = byNumber[key], contacts.indices.contains(i) else { return nil }
        return contacts[i]
    }

    /// A contact's picture, once it's here.
    public func photo(_ id: Int64?) -> Data? { id.flatMap { photos[$0] } }

    /// The last 8 digits (as MessagesStore.sameNumber compares); nil without digits.
    nonisolated static func numberKey(_ number: String) -> String? {
        let digits = number.filter(\.isNumber)
        return digits.isEmpty ? nil : String(digits.suffix(8))
    }

    /// Asks for the pictures still missing, 20 at a time, one batch at a time.
    private func nextPhotos() {
        if let since = photosInFlight, Date().timeIntervalSince(since) < 15 { return } // a reply that never came doesn't hold the rest up
        photosInFlight = nil
        photoQueue.removeAll { photos[$0] != nil }
        guard isOpen, !photoQueue.isEmpty else { return }
        let batch = Array(photoQueue.prefix(20))
        photoQueue.removeFirst(batch.count)
        photosInFlight = Date()
        request(["t": "phonebook-photos", "ids": batch])
    }

    private func linkRecents() {
        for i in recents.indices { recents[i].contact = Self.numberKey(recents[i].number).flatMap { byNumber[$0] } }
    }

    /// Sample contacts and calls for pictures (NEARSIDE_TEST_DEMO): nobody real.
    public func showDemo() {
        let people: [(String, String, String)] = [("Alex Park", "+1 555 0142", "Mobile"), ("Jordan Reyes", "+1 555 0177", "Mobile"),
                                                  ("Maya Chen", "+1 555 0109", "Work"), ("Sam Lee", "+1 555 0123", "Mobile"),
                                                  ("Taylor Brooks", "+1 555 0190", "Home")]
        handle(["t": "phonebook-contacts", "contacts": people.map { ["name": $0.0, "starred": $0.0 == "Sam Lee",
                                                                     "numbers": [["number": $0.1, "label": $0.2]]] }])
        let now = Date().timeIntervalSince1970 * 1000, hour = 3_600_000.0
        let calls: [(Int, String, Double, Int)] = [(3, "missed", 0.5, 0), (0, "outgoing", 2, 312), (1, "incoming", 5, 95),
                                                   (2, "outgoing", 26, 1260), (4, "missed", 30, 0), (3, "incoming", 50, 48)]
        handle(["t": "phonebook-calls", "calls": calls.map { ["number": people[$0.0].1, "name": people[$0.0].0, "kind": $0.1,
                                                                "date": now - $0.2 * hour, "duration": $0.3] }])
    }

    func handle(_ message: [String: Any]) {
        switch message["t"] as? String {
        case "phonebook-contacts":
            let list = (message["contacts"] as? [[String: Any]] ?? []).compactMap { Self.contact($0, id: 0) }
            contacts = list.enumerated().map { i, c in Contact(id: i, name: c.name, numbers: c.numbers, starred: c.starred, photo: c.photo) }
            byNumber = [:]
            for c in contacts { for n in c.numbers { if let key = Self.numberKey(n.number), byNumber[key] == nil { byNumber[key] = c.id } } }
            linkRecents()
            contactsLoaded = true
            contactsProblem = nil
            // Starred first, as the list shows them; at most 500.
            photoQueue = Array(search("").compactMap(\.photo).filter { photos[$0] == nil }.prefix(500))
            nextPhotos()
        case "phonebook-calls":
            recents = Self.grouped((message["calls"] as? [[String: Any]] ?? []).enumerated().compactMap { Self.call($1, id: $0) })
            linkRecents()
            recentsLoaded = true
            recentsProblem = nil
        case "phonebook-error":
            let permission = message["reason"] as? String == "permission"
            if message["list"] as? String == "calls" {
                recentsLoaded = true
                recentsProblem = permission
                    ? "Nearside on your phone isn't allowed to read recent calls. Open Nearside on your phone and allow Contacts and recent calls."
                    : "The phone couldn't load recent calls."
            } else {
                contactsLoaded = true
                contactsProblem = permission
                    ? "Nearside on your phone isn't allowed to read contacts. Open Nearside on your phone and allow Contacts and recent calls."
                    : "The phone couldn't load your contacts."
            }
        case "phonebook-photos":
            photosInFlight = nil
            for p in message["photos"] as? [[String: Any]] ?? [] {
                guard let id = (p["id"] as? NSNumber)?.int64Value, photos.count < 600,
                      let data = (p["jpeg"] as? String).flatMap({ Data(base64Encoded: $0) }), data.count <= 64_000 else { continue }
                photos[id] = data
            }
            nextPhotos()
        case "phonebook-changed":
            if isOpen { refresh() }
        default:
            break
        }
    }

    nonisolated static func contact(_ json: [String: Any], id: Int) -> Contact? {
        let numbers = (json["numbers"] as? [[String: Any]] ?? []).prefix(20).compactMap { n -> Number? in
            guard let number = n["number"] as? String, !number.isEmpty else { return nil }
            return Number(number: String(number.prefix(40)), label: String((n["label"] as? String ?? "").prefix(40)))
        }
        guard let name = json["name"] as? String, !numbers.isEmpty else { return nil }
        return Contact(id: id, name: String(name.prefix(100)), numbers: numbers, starred: json["starred"] as? Bool ?? false,
                       photo: (json["photo"] as? NSNumber)?.int64Value)
    }

    nonisolated static func call(_ json: [String: Any], id: Int) -> RecentCall? {
        guard let kind = (json["kind"] as? String).flatMap(RecentCall.Kind.init(rawValue:)) else { return nil }
        return RecentCall(id: id,
                          number: String((json["number"] as? String ?? "").prefix(40)),
                          name: (json["name"] as? String).flatMap { $0.isEmpty ? nil : String($0.prefix(100)) },
                          date: Date(timeIntervalSince1970: ((json["date"] as? NSNumber)?.doubleValue ?? 0) / 1000),
                          duration: (json["duration"] as? NSNumber)?.intValue ?? 0,
                          kind: kind)
    }

    /// Calls in a row from the same number, of the same kind and on the same day, as one line
    /// (the newest, with a count), as the phone's own call history shows them.
    nonisolated public static func grouped(_ calls: [RecentCall], calendar: Calendar = .current) -> [RecentCall] {
        var out: [RecentCall] = []
        for call in calls {
            if var last = out.last, last.kind == call.kind, !call.number.isEmpty,
               MessagesStore.sameNumber(last.number, call.number), calendar.isDate(last.date, inSameDayAs: call.date) {
                last.count += 1
                out[out.count - 1] = last
            } else {
                out.append(call)
            }
        }
        return out
    }
}
