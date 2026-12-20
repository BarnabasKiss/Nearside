import Foundation
import NativeAdb
import Testing
@testable import NearsideCore

@Suite struct PhoneFilesTests {
    @Test func onlyTheRootsAndBelow() {
        #expect(PhoneFiles.allowed("/sdcard/Download"))
        #expect(PhoneFiles.allowed("/sdcard/Documents/Receipts 2026"))
        #expect(!PhoneFiles.allowed("/sdcard"))
        #expect(!PhoneFiles.allowed("/sdcard/DownloadX"))
        #expect(!PhoneFiles.allowed("/sdcard/Download/../DCIM"))
        #expect(!PhoneFiles.allowed("/sdcard/Download/./a"))
        #expect(!PhoneFiles.allowed("/sdcard/Download//a"))
        #expect(!PhoneFiles.allowed("/data/local/tmp"))
    }

    @Test func foldersFirstThenNewestFiles() {
        let day: TimeInterval = 86_400
        let listed = [
            AdbConnection.Entry(name: "old.pdf", mode: 0o100644, size: 10, modified: Date(timeIntervalSince1970: day)),
            AdbConnection.Entry(name: "new.pdf", mode: 0o100644, size: 20, modified: Date(timeIntervalSince1970: 2 * day)),
            AdbConnection.Entry(name: "Zip", mode: 0o040755, size: 0, modified: Date()),
            AdbConnection.Entry(name: "art", mode: 0o040755, size: 0, modified: Date()),
            AdbConnection.Entry(name: ".hidden", mode: 0o100644, size: 1, modified: Date()),
            AdbConnection.Entry(name: "link", mode: 0o120777, size: 1, modified: Date()),
        ]
        let shown = PhoneFiles.entries(listed, in: "/sdcard/Download")
        #expect(shown.map(\.name) == ["art", "Zip", "new.pdf", "old.pdf"])
        #expect(shown[2].path == "/sdcard/Download/new.pdf" && shown[2].size == 20 && !shown[2].isFolder)
    }
}
