import Foundation
import Testing
@testable import NearsideCore

@Suite struct DirectChannelTests {
    @Test func framesRoundTripInAnyChunks() throws {
        let a = try #require(DirectChannel.frame(["t": "notif", "key": "1"]))
        let b = try #require(DirectChannel.frame(["t": "media", "title": String(repeating: "x", count: 70_000)]))
        let bytes = a + b
        var reader = DirectChannel.FrameReader()
        var got: [[String: Any]] = []
        var i = 0
        while i < bytes.count { // odd-sized pieces, as TLS reads arrive
            let end = min(i + 1_337, bytes.count)
            got += try reader.append(bytes.subdata(in: i..<end))
            i = end
        }
        #expect(got.map { $0["t"] as? String } == ["notif", "media"])
        #expect((got[1]["title"] as? String)?.count == 70_000)
    }

    @Test func anOversizedFrameEndsTheConnection() {
        var header = Data()
        withUnsafeBytes(of: UInt32(DirectChannel.maxFrame + 1).bigEndian) { header.append(contentsOf: $0) }
        header.append(0)
        var reader = DirectChannel.FrameReader()
        #expect(throws: (any Error).self) { try reader.append(header) }
    }

    @Test func filePiecesComeOutWithTheirStream() throws {
        // As the phone writes them (DirectServer.Session.sendData): length + 4, kind 1, stream, bytes.
        let piece = DirectChannel.dataFrame(7, Data([1, 2, 3]))
        #expect(Array(piece.prefix(9)) == [0, 0, 0, 7, 1, 0, 0, 0, 7])
        let end = try #require(DirectChannel.frame(["t": "file-end", "stream": 7, "ok": true]))
        var reader = DirectChannel.FrameReader()
        let frames = try reader.frames(piece + end)
        guard frames.count == 2, case .data(let stream, let bytes) = frames[0], case .message(let m, _) = frames[1] else {
            Issue.record("expected a piece then a message"); return
        }
        #expect(stream == 7 && bytes == Data([1, 2, 3]) && m["t"] as? String == "file-end")
        var pairing = DirectChannel.FrameReader()
        #expect(try pairing.append(piece + end).count == 1) // pairing sees messages only
    }

    @Test func aPulledFileIsWrittenAndFinishedInOrder() async throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("pull-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: file) }
        FileManager.default.createFile(atPath: file.path, contents: nil)
        let handle = try FileHandle(forWritingTo: file)
        let streams = DirectStreams()
        let id = streams.newID()
        let ok = await withCheckedContinuation { done in
            streams.expectPull(id, into: handle, done: done)
            #expect(streams.take(.data(id, Data("hello ".utf8))))
            #expect(streams.take(.data(id, Data("phone".utf8))))
            #expect(!streams.take(.message(["t": "notif", "key": "1"], 20))) // not a stream's
            #expect(streams.take(.message(["t": "file-end", "stream": Int(id), "ok": true], 40)))
        }
        #expect(ok)
        #expect(try String(contentsOf: file, encoding: .utf8) == "hello phone")
    }

    @Test func transfersFailWhenTheLinkGoes() async {
        let streams = DirectStreams()
        let id = streams.newID()
        let name = await withCheckedContinuation { done in
            streams.expectPut(id, done: done)
            streams.failAll()
        }
        #expect(name == nil)
    }

    @Test func pairingProofsMatchThePhones() {
        // The phone computes HMAC-SHA256(secret, "nearside-pair-<role>:<phone key>:<computer key>")
        // as hex (DirectKeys.hmacHex in DirectServer.kt). Same inputs, same proof; roles differ.
        let secret = Data(repeating: 0x11, count: 16), phone = Data(repeating: 0xAA, count: 32), computer = Data(repeating: 0xBB, count: 32)
        let computerProof = DirectPairingOffer.proof(secret, role: "computer", phone: phone, computer: computer)
        let phoneProof = DirectPairingOffer.proof(secret, role: "phone", phone: phone, computer: computer)
        #expect(computerProof.count == 64 && computerProof != phoneProof)
        #expect(computerProof == DirectPairingOffer.proof(secret, role: "computer", phone: phone, computer: computer))
        #expect(computerProof != DirectPairingOffer.proof(Data(repeating: 0x12, count: 16), role: "computer", phone: phone, computer: computer))
    }

    @Test func thePairingLinkKeepsItsSecretInTheFragment() {
        let offer = DirectPairingOffer(secret: Data(repeating: 1, count: 16), computerKey: Data(repeating: 2, count: 32), computerName: "Sam's MacBook")
        let link = offer.link
        #expect(link.hasPrefix("https://ramiejleh.github.io/Nearside/pair/#s="))
        #expect(link.contains("&n=Sam%27s%20MacBook"))
        #expect(!(URL(string: link)?.query?.contains("s=") ?? false)) // never sent to the server
    }
}

@Suite struct ParserFuzzTests {
    /// Random bytes never crash either reader: they throw, or yield what parses.
    @Test func randomInputNeverCrashes() {
        var rng = SystemRandomNumberGenerator()
        for _ in 0..<300 {
            let count = Int.random(in: 0..<2048, using: &rng)
            let bytes = Data((0..<count).map { _ in UInt8.random(in: 0...255, using: &rng) })
            var frames = DirectChannel.FrameReader()
            var lines = LineReader()
            for chunk in stride(from: 0, to: bytes.count, by: 97).map({ bytes[$0..<min($0 + 97, bytes.count)] }) {
                _ = try? frames.frames(Data(chunk))
                _ = try? lines.messages(Data(chunk))
            }
        }
    }

    @Test func manyFramesInOneReadAndSplitAcrossReads() throws {
        var all = Data()
        for i in 0..<500 { all.append(DirectChannel.frame(["t": "x", "i": i])!) }
        var reader = DirectChannel.FrameReader()
        var got = try reader.frames(all.prefix(1000))
        got += try reader.frames(all.dropFirst(1000))
        #expect(got.count == 500)
        if case .message(let last, _) = got.last! { #expect(last["i"] as? Int == 499) }
    }

    @Test func helperLinesSplitAcrossReads() throws {
        var reader = LineReader()
        let text = (0..<50).map { "{\"t\":\"m\",\"i\":\($0)}" }.joined(separator: "\n") + "\n"
        let data = Data(text.utf8)
        var got = try reader.messages(data.prefix(333))
        got += try reader.messages(data.dropFirst(333))
        #expect(got.map { $0.object["i"] as? Int } == (0..<50).map { $0 })
    }
}
