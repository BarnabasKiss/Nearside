#if os(Linux)
import Foundation
import Glibc

/// Finds phones on the network via mDNS, like `adb mdns services`: the Mac's dns_sd calls
/// (Discovery.swift), from Avahi's compatibility library. It's `dlopen`ed, not linked, so the
/// engine builds and runs where it's missing (CI's bare container): then nothing is found.
public enum Discovery {
    public struct Service: Sendable, Equatable {
        public let name: String  // e.g. "adb-ABC123XYZ0001-AbCdEf" (carries the serial)
        public let host: String  // e.g. "Android-12.local." (getaddrinfo resolves it through nss-mdns)
        public let port: UInt16
    }

    public static let connectType = "_adb-tls-connect._tcp"
    public static let pairingType = "_adb-tls-pairing._tcp"

    /// Everything advertising `type` that answers within `timeout`.
    public static func browse(_ type: String, timeout: TimeInterval = 1.5) -> [Service] {
        guard let api = DNSSD.api else { return [] }
        let browser = Browser()
        var ref: OpaquePointer?
        let context = Unmanaged.passUnretained(browser).toOpaque()
        guard api.browse(&ref, 0, 0, type, "local.", { _, flags, interface, error, name, type, domain, context in
            guard error == 0, flags & DNSSD.flagsAdd != 0, let name, let type, let domain, let context else { return }
            let browser = Unmanaged<Browser>.fromOpaque(context).takeUnretainedValue()
            guard browser.found.count < 64 else { return } // bounded, whatever the network sends
            browser.found.append((String(cString: name), String(cString: type), String(cString: domain), interface))
        }, context) == 0, let ref else { return [] }
        defer { api.deallocate(ref) }

        let deadline = Date().addingTimeInterval(timeout)
        pump(api, ref, until: deadline)

        // Resolve each name to host:port.
        var services: [Service] = []
        for (name, type, domain, interface) in browser.found {
            let resolver = Resolver()
            var rref: OpaquePointer?
            let rcontext = Unmanaged.passUnretained(resolver).toOpaque()
            guard api.resolve(&rref, 0, interface, name, type, domain, { _, _, _, error, _, host, port, _, _, context in
                guard error == 0, let host, let context else { return }
                let resolver = Unmanaged<Resolver>.fromOpaque(context).takeUnretainedValue()
                resolver.result = (String(cString: host), UInt16(bigEndian: port))
            }, rcontext) == 0, let rref else { continue }
            pump(api, rref, until: Date().addingTimeInterval(1)) { resolver.result != nil }
            api.deallocate(rref)
            if let (host, port) = resolver.result, isAdbName(name), !services.contains(where: { $0.name == name }) {
                services.append(Service(name: name, host: host, port: port))
            }
        }
        return services
    }

    /// Processes dns_sd replies until the deadline (or `done`).
    private static func pump(_ api: DNSSD, _ ref: OpaquePointer, until deadline: Date, done: () -> Bool = { false }) {
        let fd = api.sockFD(ref)
        guard fd >= 0 else { return }
        while !done() {
            let remaining = deadline.timeIntervalSinceNow
            guard remaining > 0 else { return }
            var pfd = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
            guard poll(&pfd, 1, Int32(remaining * 1000)) > 0 else { return }
            guard api.processResult(ref) == 0 else { return }
        }
    }

    /// adb's service names are "adb-<serial>-<random>": letters, digits, "-" and "_" only.
    static func isAdbName(_ name: String) -> Bool {
        !name.isEmpty && name.count <= 128 && name.unicodeScalars.allSatisfy {
            ($0.isASCII && ($0.properties.isAlphabetic || ("0"..."9").contains($0))) || $0 == "-" || $0 == "_"
        }
    }

    private final class Browser { var found: [(String, String, String, UInt32)] = [] }
    private final class Resolver { var result: (String, UInt16)? }
}

/// The dns_sd.h calls browsing uses, from Avahi's libdns_sd (nil if it isn't installed).
/// DNSServiceRef is an opaque pointer; errors are Int32, 0 for none.
private struct DNSSD: @unchecked Sendable {
    typealias BrowseReply = @convention(c) (OpaquePointer?, UInt32, UInt32, Int32, UnsafePointer<CChar>?,
                                            UnsafePointer<CChar>?, UnsafePointer<CChar>?, UnsafeMutableRawPointer?) -> Void
    typealias ResolveReply = @convention(c) (OpaquePointer?, UInt32, UInt32, Int32, UnsafePointer<CChar>?, UnsafePointer<CChar>?,
                                             UInt16, UInt16, UnsafePointer<UInt8>?, UnsafeMutableRawPointer?) -> Void
    typealias Browse = @convention(c) (UnsafeMutablePointer<OpaquePointer?>, UInt32, UInt32, UnsafePointer<CChar>,
                                       UnsafePointer<CChar>?, BrowseReply, UnsafeMutableRawPointer?) -> Int32
    typealias Resolve = @convention(c) (UnsafeMutablePointer<OpaquePointer?>, UInt32, UInt32, UnsafePointer<CChar>,
                                        UnsafePointer<CChar>, UnsafePointer<CChar>, ResolveReply, UnsafeMutableRawPointer?) -> Int32
    typealias SockFD = @convention(c) (OpaquePointer) -> Int32
    typealias ProcessResult = @convention(c) (OpaquePointer) -> Int32
    typealias Deallocate = @convention(c) (OpaquePointer) -> Void

    static let flagsAdd: UInt32 = 0x2 // kDNSServiceFlagsAdd

    let browse: Browse
    let resolve: Resolve
    let sockFD: SockFD
    let processResult: ProcessResult
    let deallocate: Deallocate

    static let api: DNSSD? = {
        // Avahi warns on stderr that this is a compatibility layer, once per process, unless told not to.
        setenv("AVAHI_COMPAT_NOWARN", "1", 0)
        guard let lib = dlopen("libdns_sd.so.1", RTLD_NOW | RTLD_LOCAL) ?? dlopen("libdns_sd.so", RTLD_NOW | RTLD_LOCAL) else { return nil }
        func symbol<T>(_ name: String, _: T.Type) -> T? {
            dlsym(lib, name).map { unsafeBitCast($0, to: T.self) }
        }
        guard let browse = symbol("DNSServiceBrowse", Browse.self),
              let resolve = symbol("DNSServiceResolve", Resolve.self),
              let sockFD = symbol("DNSServiceRefSockFD", SockFD.self),
              let processResult = symbol("DNSServiceProcessResult", ProcessResult.self),
              let deallocate = symbol("DNSServiceRefDeallocate", Deallocate.self) else { return nil }
        return DNSSD(browse: browse, resolve: resolve, sockFD: sockFD, processResult: processResult, deallocate: deallocate)
    }()
}
#endif
