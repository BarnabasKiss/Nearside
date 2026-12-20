import Foundation
import NativeAdb
import Testing
@testable import NearsideCore

@Suite struct AdbParsingTests {
    @Test func serialFromPairingGUID() {
        #expect(Pairing.Result(guid: "adb-ABC123XYZ0001-AbCdEf", peerKeySHA256: Data()).serial == "ABC123XYZ0001")
        #expect(Pairing.Result(guid: "garbage", peerKeySHA256: Data()).serial == nil)
    }

    @Test func pinnedKeyHexRoundTrips() {
        let key = Data((0..<32).map { UInt8($0 * 7 & 0xFF) })
        #expect(Data(hexString: key.hexString) == key)
        #expect(Data(hexString: "abc") == nil)   // odd length
        #expect(Data(hexString: "zz") == nil)    // not hex
    }
}

@Suite struct QRPairingTests {
    @Test func payloadMatchesAndroidFormat() {
        #expect(QRPairing(name: "nearside-x", password: "pw").payload == "WIFI:T:ADB;S:nearside-x;P:pw;;")
    }

    @Test func randomSessionsAreUniqueAndSafe() {
        let a = QRPairing.random(), b = QRPairing.random()
        #expect(a != b)
        #expect(a.name.hasPrefix("nearside-"))
        #expect(a.password.count == 12)
        #expect((a.name + a.password).allSatisfy { $0.isLetter || $0.isNumber || $0 == "-" })
    }
}

@Suite struct ClipHistoryTests {
    @Test func addsNewestFirst() {
        var history = ClipHistory()
        history.add("one", source: .mac)
        history.add("two", source: .android)
        #expect(history.items.map(\.text) == ["two", "one"])
    }

    @Test func copyingSameTextMovesItToTopInsteadOfDuplicating() {
        var history = ClipHistory()
        history.add("a", source: .mac)
        history.add("b", source: .mac)
        history.add("a", source: .android)
        #expect(history.items.map(\.text) == ["a", "b"])
        #expect(history.items.first?.source == .android)
    }

    @Test func respectsLimitIncludingWhenLowered() {
        var history = ClipHistory(limit: 3)
        for i in 1...5 { history.add("\(i)", source: .mac) }
        #expect(history.items.map(\.text) == ["5", "4", "3"])
        history.limit = 1
        #expect(history.items.map(\.text) == ["5"])
    }

    @Test func promoteMovesToTopAndKeepsID() {
        var history = ClipHistory()
        let first = history.add("first", source: .android)
        history.add("second", source: .mac)
        history.promote(id: first.id)
        #expect(history.items.first?.id == first.id)
        #expect(history.items.count == 2)
    }

    @Test func filtersByQueryAndSource() {
        var history = ClipHistory()
        history.add("Hello from Pixel", source: .android)
        history.add("hello from Mac", source: .mac)
        history.add("unrelated", source: .android)
        #expect(history.filtered(query: "HELLO", source: nil).count == 2)
        #expect(history.filtered(query: "hello", source: .android).map(\.text) == ["Hello from Pixel"])
        #expect(history.filtered(query: "  ", source: .android).count == 2)
    }

    @Test func removeAndClear() {
        var history = ClipHistory()
        let item = history.add("x", source: .mac)
        history.add("y", source: .mac)
        history.remove(id: item.id)
        #expect(history.items.map(\.text) == ["y"])
        history.clear()
        #expect(history.items.isEmpty)
    }

    @Test func savesOwnerOnlyAndLoadsBack() throws {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString).appendingPathComponent("history.json")
        defer { try? FileManager.default.removeItem(at: url.deletingLastPathComponent()) }
        var history = ClipHistory(limit: 10)
        history.add("persist me", source: .android)
        try history.save(to: url)

        let perms = try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int
        #expect(perms == 0o600)
        let loaded = ClipHistory.load(from: url, limit: 10)
        #expect(loaded.items == history.items)
    }

    @Test func loadingMissingOrCorruptFileGivesEmptyHistory() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        #expect(ClipHistory.load(from: url, limit: 5).items.isEmpty)
        try Data("not json".utf8).write(to: url)
        defer { try? FileManager.default.removeItem(at: url) }
        #expect(ClipHistory.load(from: url, limit: 5).items.isEmpty)
    }
}

@Suite struct FileNamesTests {
    @Test func stripsDirectoriesHiddenDotsAndControlCharacters() {
        #expect(FileNames.safe("../../etc/passwd") == "passwd")
        #expect(FileNames.safe(".hidden") == "hidden")
        #expect(FileNames.safe("a\u{0}b\nc.txt") == "abc.txt")
        #expect(FileNames.safe("") == "file")
        #expect(FileNames.safe("...") == "file")
        #expect(FileNames.safe("weird:name.pdf") == "weirdname.pdf")
    }

    @Test func numbersBeforeTheExtension() {
        #expect(FileNames.numbered("photo.jpg", 2) == "photo (2).jpg")
        #expect(FileNames.numbered("README", 3) == "README (3)")
    }

    @Test func uniqueAvoidsExistingFiles() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        #expect(FileNames.unique("a.txt", in: dir).lastPathComponent == "a.txt")
        try Data().write(to: dir.appendingPathComponent("a.txt"))
        try Data().write(to: dir.appendingPathComponent("a (2).txt"))
        #expect(FileNames.unique("a.txt", in: dir).lastPathComponent == "a (3).txt")
    }

    @Test func shellQuoteSurvivesQuotes() {
        #expect(Adb.shellQuote("it's.txt") == "'it'\\''s.txt'")
    }
}

@Suite struct MessagesStoreTests {
    @Test func sameNumberIgnoresFormattingAndCountryCode() {
        #expect(MessagesStore.sameNumber("+45 12 34 56 78", "12345678"))
        #expect(MessagesStore.sameNumber("(555) 010-9999", "5550109999"))
        #expect(!MessagesStore.sameNumber("12345678", "87654321"))
        #expect(MessagesStore.sameNumber("Netflix", "Netflix"))
    }

    @Test func parsesThreadsAndMessages() {
        let thread = MessagesStore.thread(["thread": NSNumber(value: 7), "address": "+4512345678", "name": "",
                                           "snippet": "hi", "date": NSNumber(value: 1_700_000_000_000), "out": true, "unread": NSNumber(value: 2)])
        #expect(thread?.id == 7)
        #expect(thread?.title == "+4512345678") // empty name falls back to the number
        #expect(thread?.unread == 2)
        #expect(thread?.date == Date(timeIntervalSince1970: 1_700_000_000))
        let message = MessagesStore.message(["id": NSNumber(value: 3), "body": "yo", "date": NSNumber(value: 0), "out": false])
        #expect(message?.outgoing == false && message?.failed == false)
        #expect(MessagesStore.message(["body": "no id"]) == nil)
    }

    @MainActor @Test func picturesLoadNewestFirstOneAtATime() {
        let store = MessagesStore()
        var asked: [Int64] = []
        store.transport = { message in
            if message["t"] as? String == "sms-image", let part = message["part"] as? Int64 { asked.append(part) }
        }
        store.selected = 1
        store.handle(["t": "sms-thread", "thread": NSNumber(value: 1), "messages": [
            ["id": NSNumber(value: 1), "date": NSNumber(value: 1000), "images": [NSNumber(value: 10)]],
            ["id": NSNumber(value: 2), "date": NSNumber(value: 2000), "images": [NSNumber(value: 20)]],
        ]])
        #expect(asked == [20]) // the newest, alone
        store.handle(["t": "sms-image", "part": NSNumber(value: 20), "jpeg": Data([1]).base64EncodedString()])
        #expect(asked == [20, 10])
        #expect(store.images[20] == Data([1]))
    }

    @Test func parsesGroupsAndPictures() {
        let group = MessagesStore.thread(["thread": NSNumber(value: 9), "address": "+4511111111", "name": "Anna, Bo",
                                          "group": true, "members": [["address": "+4511111111", "name": "Anna"], ["address": "+4522222222"]]])
        #expect(group?.isGroup == true)
        #expect(group?.members.map(\.title) == ["Anna", "+4522222222"])
        #expect(MessagesStore.thread(["thread": NSNumber(value: 1), "address": "+451"])?.isGroup == false)
        let picture = MessagesStore.message(["id": NSNumber(value: 5), "mms": true, "body": "", "date": NSNumber(value: 0), "out": false,
                                             "images": [NSNumber(value: 40), NSNumber(value: 41)], "other": NSNumber(value: 1),
                                             "from": "+4522222222", "fromName": "Bo"])
        #expect(picture?.images == [40, 41])
        #expect(picture?.otherAttachments == 1)
        #expect(picture?.sender == "Bo")
        #expect(MessagesStore.message(["id": NSNumber(value: 6), "from": "+4533"])?.sender == "+4533") // no name: the number
    }
}

@Suite struct BubbleLayoutTests {
    private func msg(_ id: Int64, _ out: Bool, _ seconds: TimeInterval) -> MessagesStore.Message {
        .init(id: id, body: "", date: Date(timeIntervalSince1970: 1_700_000_000 + seconds), outgoing: out, failed: false, pending: false)
    }

    @Test func groupsCloseMessagesFromTheSameSide() {
        let messages = [msg(1, false, 0), msg(2, false, 30), msg(3, false, 60), // a run of three
                        msg(4, true, 70),                                      // reply: new run
                        msg(5, true, 70 + 600)]                                // 10 min later: new run
        let l = MessagesStore.layout(messages)
        #expect(l.map(\.first) == [true, false, false, true, true])
        #expect(l.map(\.last) == [false, false, true, true, true])
        #expect(l.map(\.header) == [true, false, false, false, false])
    }

    @Test func aGroupsRunsBreakWhenTheSenderChanges() {
        func from(_ id: Int64, _ sender: String) -> MessagesStore.Message {
            .init(id: id, body: "", date: Date(timeIntervalSince1970: 1_700_000_000 + Double(id)), outgoing: false,
                  failed: false, pending: false, sender: sender)
        }
        let l = MessagesStore.layout([from(1, "Anna"), from(2, "Anna"), from(3, "Bo")])
        #expect(l.map(\.first) == [true, false, true])
    }

    @Test func longPauseGetsAHeaderAndBreaksTheRun() {
        let l = MessagesStore.layout([msg(1, true, 0), msg(2, true, 2 * 3600)])
        #expect(l.map(\.header) == [true, true])
        #expect(l[0].last && l[1].first)
    }
}
