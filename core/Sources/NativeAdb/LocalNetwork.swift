import Foundation
#if os(Windows)
import WinSDK
private typealias SockLen = Int32
#elseif canImport(Darwin)
private typealias SockLen = socklen_t
#endif

/// Which network this computer is on, as the address it would reach the internet from: it changes
/// when the Wi-Fi does. Nothing is sent (connecting a UDP socket only picks a route). Nil offline.
public enum LocalNetwork {
    public static func current() -> String? {
        #if os(Windows)
        guard TCPSocket.started else { return nil }
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd != INVALID_SOCKET else { return nil }
        defer { closesocket(fd) }
        var to = sockaddr_in()
        to.sin_family = ADDRESS_FAMILY(AF_INET)
        to.sin_addr.S_un.S_addr = UInt32(0xC000_0201).bigEndian // a documentation address: never reached
        #elseif canImport(Darwin)
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { return nil }
        defer { close(fd) }
        var to = sockaddr_in()
        to.sin_family = sa_family_t(AF_INET)
        to.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        to.sin_addr.s_addr = UInt32(0xC000_0201).bigEndian // a documentation address: never reached
        #else
        return nil // no sockets here (the Linux portability build): the same as offline
        #endif
        #if os(Windows) || canImport(Darwin)
        to.sin_port = UInt16(9).bigEndian
        let size = SockLen(MemoryLayout<sockaddr_in>.size)
        let connected = withUnsafePointer(to: &to) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { connect(fd, $0, size) }
        }
        guard connected == 0 else { return nil }
        var local = sockaddr_in()
        var length = size
        let named = withUnsafeMutablePointer(to: &local) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(fd, $0, &length) }
        }
        guard named == 0 else { return nil }
        var text = [CChar](repeating: 0, count: 16)
        guard inet_ntop(AF_INET, &local.sin_addr, &text, 16) != nil else { return nil }
        return String(cString: text)
        #endif
    }
}
