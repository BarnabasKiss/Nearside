import Foundation
import Testing
@testable import NearsideCore

@Suite struct PhoneMediaTests {
    let start = Date(timeIntervalSince1970: 1_000)

    @Test func parsesTheMessage() throws {
        let now = try #require(NowPlaying(message: [
            "t": "media", "pkg": "com.spotify.music", "app": "Spotify", "title": "Song", "artist": "Band",
            "playing": true, "pos": 30_000, "dur": 200_000, "rate": 1.0, "can": ["prev", "next", "seek", "other"],
            "artId": "ab12",
        ], receivedAt: start))
        #expect(now.app == "Spotify")
        #expect(now.title == "Song")
        #expect(now.artist == "Band")
        #expect(now.playing)
        #expect(now.position == 30)
        #expect(now.duration == 200)
        #expect(now.can == [.prev, .next, .seek])
        #expect(now.artID == "ab12")
    }

    @Test func nothingPlaying() {
        #expect(NowPlaying(message: ["t": "media", "none": true]) == nil)
        #expect(NowPlaying(message: ["t": "media", "title": ""]) == nil)
    }

    @Test func positionMovesOnlyWhilePlaying() throws {
        let playing = try #require(NowPlaying(message: ["title": "A", "playing": true, "pos": 10_000, "dur": 60_000, "rate": 2.0], receivedAt: start))
        #expect(playing.position(at: start.addingTimeInterval(5)) == 20)
        #expect(playing.position(at: start.addingTimeInterval(100)) == 60) // not past the end
        let paused = try #require(NowPlaying(message: ["title": "A", "playing": false, "pos": 10_000], receivedAt: start))
        #expect(paused.position(at: start.addingTimeInterval(5)) == 10)
        let live = try #require(NowPlaying(message: ["title": "A", "playing": true, "pos": 0], receivedAt: start))
        #expect(live.position(at: start.addingTimeInterval(5)) == 5) // no duration: no end
    }

    @MainActor @Test func keepsTheCoverUntilItChanges() {
        let media = PhoneMedia()
        let art = Data([1, 2, 3]).base64EncodedString()
        media.handle(["title": "A", "artId": "x", "art": art])
        #expect(media.art == Data([1, 2, 3]))
        media.handle(["title": "A", "artId": "x", "playing": true]) // the same cover, not sent again
        #expect(media.art == Data([1, 2, 3]))
        media.handle(["title": "B", "artId": "y"]) // a new one not here yet
        #expect(media.art == nil)
        media.handle(["none": true])
        #expect(media.nowPlaying == nil)
    }

    @MainActor @Test func commandsGoToThePhone() {
        let media = PhoneMedia()
        var sent: [[String: Any]] = []
        media.send = { sent.append($0) }
        media.toggle() // nothing playing: nothing sent
        media.handle(["title": "A"])
        media.toggle()
        media.seek(to: 12.5)
        #expect(sent.count == 2)
        #expect(sent[0]["do"] as? String == "toggle")
        #expect(sent[1]["do"] as? String == "seek")
        #expect(sent[1]["pos"] as? Int64 == 12_500)
    }
}
