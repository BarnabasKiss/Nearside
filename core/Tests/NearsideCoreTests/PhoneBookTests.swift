import Foundation
import Testing
@testable import NearsideCore

@MainActor
@Suite struct PhoneBookTests {
    /// Today at noon: the calls are all on one day.
    private let noon = Calendar.current.date(bySettingHour: 12, minute: 0, second: 0, of: Date())!

    private func call(_ number: String, _ kind: String, _ minutesAgo: Double, name: String? = nil) -> [String: Any] {
        var c: [String: Any] = ["number": number, "kind": kind, "duration": 30,
                                "date": (noon.timeIntervalSince1970 - minutesAgo * 60) * 1000]
        if let name { c["name"] = name }
        return c
    }

    @Test func contactsAndSearch() {
        let book = PhoneBook()
        book.handle(["t": "phonebook-contacts", "contacts": [
            ["name": "Sam Lee", "numbers": [["number": "+45 12 34 56 78", "label": "Mobile"]]],
            ["name": "Alex Park", "starred": true, "numbers": [["number": "5550100", "label": "Work"]]],
            ["name": "No Number", "numbers": []],
        ]])
        #expect(book.contactsLoaded)
        #expect(book.contacts.map(\.name) == ["Sam Lee", "Alex Park"])
        #expect(book.search("").map(\.name) == ["Alex Park", "Sam Lee"]) // starred first
        #expect(book.search("sam").map(\.name) == ["Sam Lee"])
        #expect(book.search("3456").map(\.name) == ["Sam Lee"])
        #expect(book.search("555 01").map(\.name) == ["Alex Park"])
        #expect(book.search("zz").isEmpty)
        #expect(book.name(for: "12345678") == "Sam Lee")
        #expect(book.name(for: "999") == nil)
    }

    @Test func recentCallsInARowAreOneLine() {
        let book = PhoneBook()
        book.handle(["t": "phonebook-calls", "calls": [
            call("55501000", "missed", 1), call("+45 5550 1000", "missed", 2), call("55501000", "outgoing", 3),
            call("5550199", "incoming", 4, name: "Sam"), call("", "incoming", 5), call("", "incoming", 6),
            call("5550100", "strange", 7),
        ]])
        #expect(book.recents.map(\.kind) == [.missed, .outgoing, .incoming, .incoming, .incoming])
        #expect(book.recents.map(\.count) == [2, 1, 1, 1, 1]) // unknown numbers aren't merged
        #expect(book.recents[2].title == "Sam")
        #expect(book.recents[3].title == "Unknown caller")
    }

    @Test func problemsAndFailedCalls() {
        let book = PhoneBook()
        book.handle(["t": "phonebook-error", "list": "calls", "reason": "permission"])
        #expect(book.recentsLoaded && book.recentsProblem != nil && book.contactsProblem == nil)
        book.handle(["t": "phonebook-calls", "calls": []])
        #expect(book.recentsProblem == nil)
    }

    @Test func picturesComeInBatchesWhileOpen() {
        let book = PhoneBook()
        var sent: [[String: Any]] = []
        book.transport = { sent.append($0) }
        book.isOpen = true
        sent = []
        let people = (1...25).map { ["name": "P\($0)", "photo": $0, "numbers": [["number": "5550\(1000 + $0)", "label": ""]]] as [String: Any] }
        book.handle(["t": "phonebook-contacts", "contacts": people])
        #expect(sent.count == 1 && (sent[0]["ids"] as? [Int64])?.count == 20)
        book.handle(["t": "phonebook-calls", "calls": [call("55501003", "incoming", 1)]])
        #expect(book.recents.first?.contact == 2) // P3
        book.handle(["t": "phonebook-photos", "photos": [["id": 3, "jpeg": Data([1, 2]).base64EncodedString()]]])
        #expect(book.photo(3) == Data([1, 2]))
        #expect(sent.count == 2 && (sent[1]["ids"] as? [Int64])?.count == 5)
        book.isOpen = false
        #expect(book.photo(3) == nil)
    }

    @Test func fetchesOnlyWhileOpen() {
        let book = PhoneBook()
        var sent: [String] = []
        book.transport = { sent.append($0["t"] as? String ?? "") }
        book.handle(["t": "phonebook-changed"])
        #expect(sent.isEmpty)
        book.isOpen = true
        #expect(sent == ["phonebook-contacts", "phonebook-calls"])
        book.handle(["t": "phonebook-changed"])
        #expect(sent.count == 4)
    }
}

@Suite struct SetupMessageTests {
    @Test func xiaomisBlockedInstallSaysWhichSwitch() {
        #expect(SyncEngine.friendly("adb: failed to install: Failure [INSTALL_FAILED_USER_RESTRICTED: Install canceled by user]").contains("Install via USB"))
        #expect(SyncEngine.friendly("Failure [INSTALL_FAIL_USER_RESTRICTED]").contains("Install via USB"))
        #expect(SyncEngine.friendly("something else") == "something else")
    }
}
