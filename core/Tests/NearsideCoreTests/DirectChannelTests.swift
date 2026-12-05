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
