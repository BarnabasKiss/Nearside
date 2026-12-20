import Foundation

/// A TLS 1.3 connection to the Nearside phone app itself (the setup without Wireless debugging),
/// with the same identity and pinning as adb's: this computer's adb key as its client
/// certificate, and the phone's public key checked against the pinned one before any data flows.
/// Blocking: use it off the main thread. One reader thread and any writer may use it at once.
public final class SecureLink: @unchecked Sendable {
    private let tls: TLSChannel
    /// SHA-256 of the phone's public key (to pin when pairing).
    public var peerKeySHA256: Data { tls.peerKeySHA256 }

    /// `expectedPeerKey`: the pinned phone key; nil only while pairing (the pairing proof then
    /// checks the key, and the caller pins it).
    public static func connect(host: String, port: UInt16, key: AdbKey, expectedPeerKey: Data?, timeout: TimeInterval = 5) throws -> SecureLink {
        let socket = try TCPSocket(host: host, port: port, timeout: timeout)
        // A handshake that never comes (something else listening there) gives up too. The
        // socket turns non-blocking after it, where this has no effect.
        socket.setReadTimeout(timeout)
        do {
            // The phone's server speaks only after the computer, so no peek for a first byte.
            return SecureLink(try TLSChannel(socket: socket, key: key, expectedPeerKey: expectedPeerKey, peekAfterHandshake: false))
        } catch {
            socket.close()
            throw error
        }
    }

    private init(_ tls: TLSChannel) { self.tls = tls }

    /// Some bytes (blocks until there are some); throws once the connection is gone.
    public func read() throws -> Data {
        var buffer = [UInt8](repeating: 0, count: 64 * 1024)
        let n = try buffer.withUnsafeMutableBytes { try tls.read(into: $0) }
        return Data(buffer[0..<n])
    }

    public func write(_ data: Data) throws { try tls.write(data) }

    public func close() { tls.close() }
}

extension AdbKey {
    /// SHA-256 of this computer's public key: what the phone pins, and what the pairing code
    /// carries so the phone knows which computer to accept.
    public var publicKeySHA256: Data? { NativeAdb.publicKeySHA256(certificate) }
}
