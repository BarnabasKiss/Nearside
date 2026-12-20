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
/// Frames: a 4-byte big-endian length, a kind byte, then the bytes. Kind 0 is a JSON message;
/// kind 1 is a piece of a file: a 4-byte stream id, then the bytes (see `DirectStreams`).
@MainActor
final class DirectChannel: PhoneChannel {
    let capabilities: Set<Capability> = [.app]
    private(set) var isConnected = false
    var onMessage: (([String: Any]) -> Void)?
    var onDisconnect: (() -> Void)?

    private var link: SecureLink?
    private var connecting = false
    private let streams = DirectStreams()
    private let writer = DispatchQueue(label: "dev.nearside.direct-writer")
    var isIdle: Bool { link == nil && !connecting }

    nonisolated static let serviceType = "_nearside._tcp"
    /// Where the phone app listens unless something else has the port (DirectServer.PORT): what's
    /// tried across this network when mDNS doesn't reach this computer (see PhoneAddress).
    nonisolated static let port: UInt16 = 47414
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
        var tried: [PhoneAddress.Endpoint] = []
        for service in Discovery.browse(serviceType) where service.name == name {
            guard let host = Native.ipv4(service.host) else { continue }
            let endpoint = PhoneAddress.Endpoint(host: host, port: service.port)
            tried.append(endpoint)
            if let link = try? SecureLink.connect(host: host, port: service.port, key: key, expectedPeerKey: pinnedKey) {
                PhoneAddress.remember(.direct, endpoint)
                return link
            }
        }
        // mDNS found nothing that worked: the last address, then this network on the app's port.
        // The phone's key is pinned, so nothing else on the network can pass for it.
        guard LocalNetwork.current() != nil else { return nil }
        for endpoint in PhoneAddress.fallback(.direct, sweepPort: port, tried: tried) {
            if let link = try? SecureLink.connect(host: endpoint.host, port: endpoint.port, key: key, expectedPeerKey: pinnedKey) {
                Log("discovery").notice("direct: reached the phone without mDNS")
                PhoneAddress.remember(.direct, endpoint)
                return link
            }
        }
        return nil
    }

    private func attach(_ link: SecureLink) {
        self.link = link
        isConnected = true
        nonisolated(unsafe) weak var channel = self
        let streams = self.streams
        let reader = Thread {
            var frames = FrameReader()
            var why = "closed"
            while true {
                let data: Data
                do { data = try link.read() } catch { why = "\(error)"; break }
                let all: [Frame]
                do { all = try frames.frames(data) } catch { why = "\(error)"; break }
                // Files are written here as they arrive; only messages go to the main thread.
                let messages: [[String: Any]] = all.compactMap { frame in
                    if case .message(let message, let bytes) = frame { MessageTrace.received("direct", message, bytes: bytes) }
                    if streams.take(frame) { return nil }
                    if case .message(let message, _) = frame { return message }
                    return nil
                }
                // Decoded here, off the main thread; handed over whole (JSON values aren't Sendable).
                nonisolated(unsafe) let batch = messages
                if !batch.isEmpty { DispatchQueue.main.async { for m in batch { channel?.onMessage?(m) } } }
            }
            Log("direct").notice("the link to the phone ended: \(why)")
            DispatchQueue.main.async { channel?.closed(link) }
        }
        reader.name = "direct-reader"
        reader.start()
    }

    private func closed(_ link: SecureLink) {
        guard self.link === link else { return }
        self.link = nil
        isConnected = false
        streams.failAll()
        onDisconnect?()
    }

    /// Copies the phone file at `path` (a photo, or one the phone app staged) to `local`; false
    /// if it couldn't. The phone app only reads what Android lets it read.
    func pull(_ path: String, to local: URL) async -> Bool {
        guard link != nil, FileManager.default.createFile(atPath: local.path, contents: nil),
              let handle = try? FileHandle(forWritingTo: local) else { return false }
        let id = streams.newID()
        return await withCheckedContinuation { done in
            streams.expectPull(id, into: handle, done: done)
            send(["t": "file-get", "path": path, "stream": Int(id)])
        }
    }

    /// Sends `file` to the phone, into `folder` ("Download/Nearside" if nil, or
    /// "Pictures/Nearside"): the name it was saved under, or nil.
    func push(_ file: URL, folder: String? = nil) async -> String? {
        guard let link, let input = try? FileHandle(forReadingFrom: file) else { return nil }
        let id = streams.newID()
        var header: [String: Any] = ["t": "file-put", "stream": Int(id), "name": file.lastPathComponent]
        if let folder { header["folder"] = folder }
        guard let start = Self.frame(header) else { return nil }
        let writer = self.writer
        return await withCheckedContinuation { done in
            streams.expectPut(id, done: done)
            // Read and written a piece at a time, each waiting for the last: a big file never
            // sits in memory. A failed write closes the link, which fails the transfer.
            Thread {
                defer { try? input.close() }
                func write(_ frame: Data) -> Bool {
                    writer.sync { (try? link.write(frame)) != nil }
                }
                guard write(start) else { return link.close() }
                // Exactly the file's size, never a read past its end: on Windows that throws
                // rather than returning nothing, which failed every file sent from a PC.
                let size = (try? FileManager.default.attributesOfItem(atPath: file.path)[.size] as? NSNumber)?.intValue ?? 0
                var sent = 0
                while sent < size {
                    guard let chunk = try? input.read(upToCount: min(Self.chunk, size - sent)), !chunk.isEmpty else { break }
                    guard write(Self.dataFrame(id, chunk)) else { return link.close() }
                    sent += chunk.count
                }
                let ok = sent == size
                if !ok { Log("direct").error("sent \(sent) of \(size) bytes of a file") }
                if let end = Self.frame(["t": "file-end", "stream": Int(id), "ok": ok]), !write(end) { link.close() }
            }.start()
        }
    }

    nonisolated static let chunk = 256 * 1024

    nonisolated static func dataFrame(_ stream: UInt32, _ bytes: Data) -> Data {
        var frame = Data(capacity: bytes.count + 9)
        withUnsafeBytes(of: UInt32(bytes.count + 4).bigEndian) { frame.append(contentsOf: $0) }
        frame.append(1)
        withUnsafeBytes(of: stream.bigEndian) { frame.append(contentsOf: $0) }
        frame.append(bytes)
        return frame
    }

    func send(_ message: [String: Any]) {
        guard let link else { return MessageTrace.dropped(message, "the direct link isn't open") }
        guard let frame = Self.frame(message) else { return MessageTrace.dropped(message, "too big for a frame") }
        MessageTrace.sent("direct", message, bytes: frame.count)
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

    enum Frame {
        /// A message, and its size in bytes.
        case message([String: Any], Int)
        /// A piece of a file: its stream, and the bytes.
        case data(UInt32, Data)
    }

    /// Frames out of bytes as they arrive. Throws on a frame over `maxFrame` (the connection ends).
    struct FrameReader {
        private var pending = Data()

        /// The messages only (pairing, which has no files).
        mutating func append(_ data: Data) throws -> [[String: Any]] {
            try frames(data).compactMap { if case .message(let m, _) = $0 { m } else { nil } }
        }

        mutating func frames(_ data: Data) throws -> [Frame] {
            pending.append(data)
            var frames: [Frame] = []
            var start = pending.startIndex
            while pending.endIndex - start >= 5 {
                let length = pending[start..<start + 4].reduce(0) { $0 << 8 | Int($1) }
                guard length <= DirectChannel.maxFrame else { throw AdbError.protocolError("frame of \(length) bytes") }
                guard pending.endIndex - start >= 5 + length else { break }
                let kind = pending[start + 4]
                let body = pending[(start + 5)..<(start + 5 + length)]
                start += 5 + length
                if kind == 0, let message = try? JSONSerialization.jsonObject(with: body) as? [String: Any] {
                    frames.append(.message(message, length))
                } else if kind == 1, body.count >= 4 {
                    let stream = body.prefix(4).reduce(UInt32(0)) { $0 << 8 | UInt32($1) }
                    frames.append(.data(stream, Data(body.dropFirst(4))))
                }
            }
            // Trimmed once per read: removing each frame from the front copied the rest every time.
            if start > pending.startIndex { pending.removeSubrange(pending.startIndex..<start) }
            if pending.isEmpty { pending = Data() } // let go of the grown buffer
            return frames
        }
    }
}

/// Files in flight over the direct link. A pull: the computer asks for a file ("file-get" with a
/// new stream id), the phone sends its pieces, then {"t":"file-end","stream","ok"}. A push: the
/// computer sends {"t":"file-put","stream","name"}, the pieces and "file-end"; the phone answers
/// {"t":"file-put-done","stream","name"} (no name: it failed). Pieces are taken on the reader
/// thread, in order, so a file is complete before its "file-end" is.
final class DirectStreams: @unchecked Sendable {
    private let lock = NSLock()
    private var next: UInt32 = 1
    private var pulls: [UInt32: (handle: FileHandle, failed: Bool, done: CheckedContinuation<Bool, Never>)] = [:]
    private var puts: [UInt32: CheckedContinuation<String?, Never>] = [:]

    func newID() -> UInt32 { lock.withLock { defer { next &+= 1 }; return next } }

    func expectPull(_ id: UInt32, into handle: FileHandle, done: CheckedContinuation<Bool, Never>) {
        lock.withLock { pulls[id] = (handle, false, done) }
    }

    func expectPut(_ id: UInt32, done: CheckedContinuation<String?, Never>) {
        lock.withLock { puts[id] = done }
    }

    /// True when the frame was a stream's (and is used up).
    func take(_ frame: DirectChannel.Frame) -> Bool {
        switch frame {
        case .data(let id, let bytes):
            guard let pull = lock.withLock({ pulls[id] }) else { return true } // a stream given up on
            if !pull.failed, (try? pull.handle.write(contentsOf: bytes)) == nil {
                lock.withLock { pulls[id]?.failed = true }
            }
            return true
        case .message(let message, _):
            guard let id = (message["stream"] as? NSNumber)?.uint32Value else { return false }
            switch message["t"] as? String {
            case "file-end":
                guard let pull = lock.withLock({ pulls.removeValue(forKey: id) }) else { return true }
                let closed = (try? pull.handle.close()) != nil
                pull.done.resume(returning: message["ok"] as? Bool == true && !pull.failed && closed)
                return true
            case "file-put-done":
                lock.withLock { puts.removeValue(forKey: id) }?.resume(returning: message["name"] as? String)
                return true
            default:
                return false
            }
        }
    }

    /// The link is gone: every transfer fails.
    func failAll() {
        let (p, q) = lock.withLock { () -> ([UInt32: (handle: FileHandle, failed: Bool, done: CheckedContinuation<Bool, Never>)], [UInt32: CheckedContinuation<String?, Never>]) in
            defer { pulls = [:]; puts = [:] }
            return (pulls, puts)
        }
        for pull in p.values { try? pull.handle.close(); pull.done.resume(returning: false) }
        for put in q.values { put.resume(returning: nil) }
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
            var tried: [PhoneAddress.Endpoint] = []
            for service in Discovery.browse(DirectChannel.serviceType) {
                guard let host = Native.ipv4(service.host) else { continue }
                let endpoint = PhoneAddress.Endpoint(host: host, port: service.port)
                tried.append(endpoint)
                if let paired = tryPair(endpoint, key: key) { return paired }
            }
            // mDNS may not reach this computer: the phone app's port across this network too. Any
            // phone found must still prove it scanned this pairing's code.
            for endpoint in PhoneAddress.fallback(.direct, sweepPort: DirectChannel.port, tried: tried, interval: 10) {
                if let paired = tryPair(endpoint, key: key) {
                    Log("discovery").notice("direct: paired without mDNS")
                    return paired
                }
            }
            Thread.sleep(forTimeInterval: 1)
        }
        return nil
    }

    private func tryPair(_ endpoint: PhoneAddress.Endpoint, key: AdbKey) -> (phoneKey: Data, model: String)? {
        guard let link = try? SecureLink.connect(host: endpoint.host, port: endpoint.port, key: key, expectedPeerKey: nil) else { return nil }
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
            PhoneAddress.remember(.direct, endpoint)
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
