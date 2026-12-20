import Foundation
import NativeAdb

/// Where the phone was last reached, and how to look for it when mDNS finds nothing: some
/// computers never see the phone's mDNS (a PC on a cable, behind a router that keeps its Wi-Fi's
/// multicast to the Wi-Fi). Then the phone is tried at its last address, and, at most every
/// `sweepInterval`, at every address of this computer's network on the port it's expected on.
/// Whatever answers still proves its key, as when mDNS finds it.
enum PhoneAddress {
    /// adb's Wireless debugging, or the phone app's own server (the setup without it).
    enum Kind: String { case adb, direct }

    struct Endpoint: Equatable, Sendable {
        let host: String
        let port: UInt16
    }

    static let sweepInterval: TimeInterval = 30
    private static let log = Log("discovery")

    static func last(_ kind: Kind) -> Endpoint? {
        guard let text = UserDefaults.standard.string(forKey: key(kind)) else { return nil }
        return parse(text)
    }

    /// After a connection: kept for the next time mDNS finds nothing.
    static func remember(_ kind: Kind, _ endpoint: Endpoint) {
        guard last(kind) != endpoint else { return }
        UserDefaults.standard.set("\(endpoint.host):\(endpoint.port)", forKey: key(kind))
        saveSettingsNow()
    }

    static func forget() {
        for kind in [Kind.adb, .direct] { UserDefaults.standard.removeObject(forKey: key(kind)) }
        saveSettingsNow()
    }

    /// Where to try once mDNS has found nothing, `tried` aside: the last address, then (when
    /// `sweepPort` is known and the last sweep was long enough ago) everything on this network
    /// listening on it. Blocking: call it off the main thread.
    static func fallback(_ kind: Kind, sweepPort: UInt16?, tried: [Endpoint] = [], interval: TimeInterval = sweepInterval) -> [Endpoint] {
        var endpoints: [Endpoint] = []
        if let last = last(kind), !tried.contains(last) { endpoints.append(last) }
        if let port = sweepPort, sweepDue(kind, interval: interval) {
            let found = Neighbours.listening(on: port).map { Endpoint(host: $0, port: port) }
            log.info("\(kind.rawValue): tried this network's addresses on port \(port): \(found.count) answered")
            endpoints += found.filter { !endpoints.contains($0) && !tried.contains($0) }
        }
        return endpoints
    }

    static func parse(_ text: String) -> Endpoint? {
        guard let colon = text.lastIndex(of: ":"), let port = UInt16(text[text.index(after: colon)...]), port > 0 else { return nil }
        let host = String(text[..<colon])
        guard !Neighbours.addresses(around: host).isEmpty else { return nil } // an IPv4 address
        return Endpoint(host: host, port: port)
    }

    private static func key(_ kind: Kind) -> String { "lastPhoneAddress.\(kind.rawValue)" }

    private static let lock = NSLock()
    nonisolated(unsafe) private static var lastSweep: [Kind: Date] = [:]

    private static func sweepDue(_ kind: Kind, interval: TimeInterval) -> Bool {
        lock.withLock {
            if let at = lastSweep[kind], Date().timeIntervalSince(at) < interval { return false }
            lastSweep[kind] = Date()
            return true
        }
    }
}
