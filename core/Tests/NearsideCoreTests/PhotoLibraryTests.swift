import Foundation
import Testing
@testable import NearsideCore

@MainActor @Suite struct PhotoLibraryTests {
    private func item(_ id: Int) -> [String: Any] {
        ["id": id, "name": "IMG_\(id).jpg", "path": "/sdcard/DCIM/Camera/IMG_\(id).jpg", "date": 1_700_000_000_000.0]
    }

    private func linked() -> (PhotoLibrary, () -> [[String: Any]]) {
        let library = PhotoLibrary()
        var sent: [[String: Any]] = []
        library.send = { sent.append($0) }
        library.linked()
        return (library, { sent })
    }

    @Test func pagesFollowTheCursorAndAskForThumbnails() throws {
        let (library, sent) = linked()
        library.open()
        let first = try #require(sent().last)
        #expect(first["t"] as? String == "library-page" && first["before"] == nil)
        library.loadMore() // one page at a time
        #expect(sent().count == 1)
        library.handle(["t": "library-page", "req": first["req"]!, "items": [item(9), item(8)], "more": true,
                        "next": ["date": 1_700_000_000, "id": 8]])
        #expect(library.items.map(\.id) == [9, 8] && library.more && !library.loading)
        #expect((sent().last?["ids"] as? [NSNumber])?.map(\.int64Value) == [9, 8])
        library.loadMore()
        let second = try #require(sent().last)
        #expect((second["before"] as? [String: Any])?["id"] as? NSNumber == 8)
        library.handle(["t": "library-page", "req": second["req"]!, "items": [item(8), item(7)], "more": false])
        #expect(library.items.map(\.id) == [9, 8, 7] && !library.more) // no repeats
        library.handle(["t": "library-thumb", "id": 7, "jpeg": Data([1, 2]).base64EncodedString()])
        library.handle(["t": "library-thumb", "id": 99, "jpeg": Data([1, 2]).base64EncodedString()]) // not listed
        #expect(library.thumbnails.keys.sorted() == [7])
    }

    @Test func aStalePageIsIgnoredAndClosingForgets() throws {
        let (library, sent) = linked()
        library.open()
        let ask = try #require(sent().last)
        library.close()
        #expect(sent().last?["t"] as? String == "library-close")
        library.open()
        library.handle(["t": "library-page", "req": ask["req"]!, "items": [item(1)], "more": false]) // for the earlier window
        #expect(library.items.isEmpty && library.loading)
    }

    @Test func waitsForThePhoneBeforeAsking() {
        let library = PhotoLibrary()
        var sent: [[String: Any]] = []
        library.send = { sent.append($0) }
        library.open()
        #expect(sent.isEmpty)
        library.linked()
        #expect(sent.first?["t"] as? String == "library-page")
    }
}
