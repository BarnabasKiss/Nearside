#if canImport(CryptoKit)
import CryptoKit
#else
import Crypto
#endif
import Foundation
import NativeAdb

/// The link to the phone app itself, for the setup without Wireless debugging (the phone's
/// side is android/.../direct/DirectServer.kt). TLS 1.3 with both keys pinned; this computer
/// only ever connects out, so nothing listens here and no firewall asks.
///
/// Frames: a 4-byte big-endian length, a kind byte (0: a JSON message), then the bytes.
@MainActor
final class DirectChannel: PhoneChannel {
    let capabilities: Set<Capability> = [.app]
    private(set) var isConnected = false
    var onMessage: (([String: Any]) -> Void)?
    var onDisconnect: (() -> Void)?

    private var link: SecureLink?
    private var connecting = false
    private let writer = DispatchQueue(label: "dev.nearside.direct-writer")
    var isIdle: Bool { link == nil && !connecting }

    nonisolated static let serviceType = "_nearside._tcp"
    nonisolated static let maxFrame = 16 * 1024 * 1024

    /// Finds the pinned phone on this network and connects; nothing happens if it isn't there.
    func connect(pinnedKey: Data) {
        guard isIdle, let key = Native.key() else { return }
        connecting = true
        Task {
            let opened = await Task.detached { Self.open(pinnedKey: pinnedKey, key: key) }.value
            connecting = false
            if let opened { attach(opened) }
        }
    }

    nonisolated private static func open(pinnedKey: Data, key: AdbKey) -> SecureLink? {
        let name = "nearside-" + pinnedKey.hex.prefix(16)
        for service in Discovery.browse(serviceType) where service.name == name {
            guard let host = Native.address(service) else { continue }
            if let link = try? SecureLink.connect(host: host, port: service.port, key: key, expectedPeerKey: pinnedKey) { return link }
        }
        return nil
    }

    private func attach(_ link: SecureLink) {
        self.link = link
        isConnected = true
        nonisolated(unsafe) weak var channel = self
        let reader = Thread {
            var frames = FrameReader()
            while let data = try? link.read() {
                guard let messages = try? frames.append(data) else { break }
                // Decoded here, off the main thread; handed over whole (JSON values aren't Sendable).
                nonisolated(unsafe) let batch = messages
                if !batch.isEmpty { DispatchQueue.main.async { for m in batch { channel?.onMessage?(m) } } }
            }
            DispatchQueue.main.async { channel?.closed(link) }
        }
        reader.name = "direct-reader"
        reader.start()
    }

    private func closed(_ link: SecureLink) {
        guard self.link === link else { return }
        self.link = nil
        isConnected = false
        onDisconnect?()
    }

    func send(_ message: [String: Any]) {
        guard let link, let frame = Self.frame(message) else { return }
        writer.async { if (try? link.write(frame)) == nil { link.close() } }
    }

    func disconnect() { link?.close() }

    nonisolated static func frame(_ message: [String: Any]) -> Data? {
        guard let json = try? JSONSerialization.data(withJSONObject: message), json.count <= maxFrame else { return nil }
        var frame = Data(capacity: json.count + 5)
        withUnsafeBytes(of: UInt32(json.count).bigEndian) { frame.append(contentsOf: $0) }
        frame.append(0)
        frame.append(json)
        return frame
    }

    /// Frames out of bytes as they arrive. Throws on a frame over `maxFrame` (the connection ends).
    struct FrameReader {
        private var pending = Data()

        mutating func append(_ data: Data) throws -> [[String: Any]] {
            pending.append(data)
            var messages: [[String: Any]] = []
            while pending.count >= 5 {
                let start = pending.startIndex
                let length = pending[start..<start + 4].reduce(0) { $0 << 8 | Int($1) }
                guard length <= DirectChannel.maxFrame else { throw AdbError.protocolError("frame of \(length) bytes") }
                guard pending.count >= 5 + length else { break }
                let kind = pending[start + 4]
                let body = pending[(start + 5)..<(start + 5 + length)]
                pending.removeSubrange(start..<(start + 5 + length))
                if kind == 0, let message = try? JSONSerialization.jsonObject(with: body) as? [String: Any] { messages.append(message) }
            }
            if pending.isEmpty { pending = Data() } // let go of the grown buffer
            return messages
        }
    }
}

/// Pairing for the setup without Wireless debugging. The computer shows a code linking to
/// Nearside's website with a one-time 128-bit secret and this computer's key; the phone's app
/// opens from it, asks the user, and waits for this computer. The computer then connects to
/// each Nearside phone it can see: the phone only takes the computer the link named, and only
/// after it proves the secret (bound to both keys); the phone proves it too. Then each pins the
/// other's key.
public struct DirectPairingOffer: Sendable, Equatable {
    public let secret: Data
    public let computerKey: Data
    public let computerName: String

    /// What the code shows: the website's pairing page, everything in the fragment (never sent
    /// to the server). The page opens the app with the same values (nearside://pair?…).
    public var link: String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        let name = computerName.addingPercentEncoding(withAllowedCharacters: allowed) ?? "computer"
        return "https://ramiejleh.github.io/Nearside/pair/#s=\(secret.hex)&c=\(computerKey.hex)&n=\(name)"
    }

    public static func make(computerName: String) -> DirectPairingOffer? {
        guard let key = Native.key()?.publicKeySHA256 else { return nil }
        var secret = Data(count: 16)
        let ok = secret.withUnsafeMutableBytes { SecRandomCopyBytesCompat($0.baseAddress!, 16) }
        guard ok else { return nil }
        return DirectPairingOffer(secret: secret, computerKey: key, computerName: computerName)
    }

    static func proof(_ secret: Data, role: String, phone: Data, computer: Data) -> String {
        let message = Data("nearside-pair-\(role):\(phone.hex):\(computer.hex)".utf8)
        return Data(HMAC<SHA256>.authenticationCode(for: message, using: SymmetricKey(data: secret))).hex
    }

    /// Looks for the phone for up to `seconds`: its key and model once paired, nil otherwise.
    /// Blocking: call it off the main thread.
    public func complete(within seconds: TimeInterval) -> (phoneKey: Data, model: String)? {
        guard let key = Native.key() else { return nil }
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            for service in Discovery.browse(DirectChannel.serviceType) {
                if let paired = tryPair(service, key: key) { return paired }
            }
            Thread.sleep(forTimeInterval: 1)
        }
        return nil
    }

    private func tryPair(_ service: Discovery.Service, key: AdbKey) -> (phoneKey: Data, model: String)? {
        guard let host = Native.address(service),
              let link = try? SecureLink.connect(host: host, port: service.port, key: key, expectedPeerKey: nil) else { return nil }
        defer { link.close() }
        let phone = link.peerKeySHA256
        let ask: [String: Any] = ["t": "pair", "proof": Self.proof(secret, role: "computer", phone: phone, computer: computerKey), "name": computerName]
        guard let frame = DirectChannel.frame(ask), (try? link.write(frame)) != nil else { return nil }
        var reader = DirectChannel.FrameReader()
        let deadline = Date().addingTimeInterval(5)
        while Date() < deadline, let data = try? link.read() {
            guard let messages = try? reader.append(data) else { return nil }
            guard let answer = messages.first else { continue }
            let expected = Self.proof(secret, role: "phone", phone: phone, computer: computerKey)
            guard answer["t"] as? String == "paired", let proof = answer["proof"] as? String,
                  Data(proof.utf8).elementsEqualConstantTime(Data(expected.utf8)) else { return nil }
            return (phone, answer["model"] as? String ?? "your phone")
        }
        return nil
    }
}

extension Data {
    var hex: String { map { String(format: "%02x", $0) }.joined() }

    init?(hex: String) {
        guard hex.count % 2 == 0 else { return nil }
        var data = Data(capacity: hex.count / 2)
        var index = hex.startIndex
        while index < hex.endIndex {
            let next = hex.index(index, offsetBy: 2)
            guard let byte = UInt8(hex[index..<next], radix: 16) else { return nil }
            data.append(byte)
            index = next
        }
        self = data
    }

    func elementsEqualConstantTime(_ other: Data) -> Bool {
        guard count == other.count else { return false }
        return zip(self, other).reduce(0) { $0 | ($1.0 ^ $1.1) } == 0
    }
}

/// Cryptographically random bytes on every platform.
func SecRandomCopyBytesCompat(_ buffer: UnsafeMutableRawPointer, _ count: Int) -> Bool {
    let key = SymmetricKey(size: .init(bitCount: count * 8))
    key.withUnsafeBytes { buffer.copyMemory(from: $0.baseAddress!, byteCount: count) }
    return true
}
