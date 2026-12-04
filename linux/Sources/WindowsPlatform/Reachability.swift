import Foundation
#if canImport(Glibc)
import Glibc
#endif

/// Network changes and waking from sleep, looked for every 3 s (cheap: no subprocess, no D-Bus):
/// - the computer's IPv4 addresses and the interfaces that are up (a new Wi-Fi network, a cable,
///   a VPN); IPv6 addresses aren't compared, as their privacy addresses rotate by themselves;
/// - more time passed than the run loop saw: CLOCK_BOOTTIME counts a suspend, CLOCK_MONOTONIC doesn't.
@MainActor enum Reachability {
    private static var timer: Timer?

    static func watch(_ changed: @escaping @MainActor () -> Void) {
        timer?.invalidate()
        var addresses = current()
        var clocks = (boot: seconds(CLOCK_BOOTTIME), awake: seconds(CLOCK_MONOTONIC))
        timer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { _ in
            MainActor.assumeIsolated {
                let now = current()
                let newClocks = (boot: seconds(CLOCK_BOOTTIME), awake: seconds(CLOCK_MONOTONIC))
                let slept = (newClocks.boot - clocks.boot) - (newClocks.awake - clocks.awake) > 5
                clocks = newClocks
                guard now != addresses || slept else { return }
                addresses = now
                changed()
            }
        }
    }

    private static func seconds(_ clock: clockid_t) -> Double {
        var time = timespec()
        clock_gettime(clock, &time)
        return Double(time.tv_sec) + Double(time.tv_nsec) / 1e9
    }

    /// "interface" for each one up (not loopback), "interface address" for each IPv4 address.
    private static func current() -> Set<String> {
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let first = list else { return [] }
        defer { freeifaddrs(list) }
        var result: Set<String> = []
        for entry in sequence(first: first, next: { $0.pointee.ifa_next }) {
            let flags = Int32(bitPattern: entry.pointee.ifa_flags)
            guard flags & Int32(IFF_UP) != 0, flags & Int32(IFF_RUNNING) != 0, flags & Int32(IFF_LOOPBACK) == 0 else { continue }
            let name = String(cString: entry.pointee.ifa_name)
            result.insert(name)
            guard let address = entry.pointee.ifa_addr, address.pointee.sa_family == sa_family_t(AF_INET) else { continue }
            var text = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
            address.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { ipv4 in
                var bytes = ipv4.pointee.sin_addr
                _ = inet_ntop(AF_INET, &bytes, &text, socklen_t(text.count))
            }
            result.insert("\(name) \(cString(text))")
        }
        return result
    }
}
