import Foundation

/// The phone without mDNS: the addresses on this computer's network that accept a connection on
/// a port. For networks whose multicast never reaches this computer (a PC on a cable, behind a
/// router that keeps its Wi-Fi's multicast to the Wi-Fi), where `Discovery` finds nothing.
/// Only a TCP connection is opened, then closed: whoever answers still has to prove its key.
public enum Neighbours {
    /// Every other address of `local`'s network, taken as its /24 (as home networks are):
    /// x.y.z.1 to x.y.z.254 without `local`. Empty for anything that isn't an IPv4 address.
    public static func addresses(around local: String) -> [String] {
        let parts = local.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 4, parts.allSatisfy({ $0.count <= 3 && UInt8($0) != nil }) else { return [] }
        let prefix = parts.prefix(3).joined(separator: ".")
        return (1...254).map { "\(prefix).\($0)" }.filter { $0 != local }
    }

    /// The addresses of this computer's network listening on `port`, each tried for `timeout`,
    /// `parallel` at a time: about 2 s for a whole /24. Blocking: call it off the main thread.
    public static func listening(on port: UInt16, timeout: TimeInterval = 0.5, parallel: Int = 64) -> [String] {
        guard let local = LocalNetwork.current() else { return [] }
        let work = Work(addresses(around: local))
        // Threads of our own: each mostly waits on a connect, and Windows' dispatch pool runs
        // only a few such blocked tasks at once (a /24 took 13 s there, 2 s on a Mac).
        let done = DispatchGroup()
        for _ in 0..<min(parallel, work.candidates.count) {
            done.enter()
            Thread {
                while let host = work.next() {
                    if let socket = try? TCPSocket(host: host, port: port, timeout: timeout) {
                        socket.close()
                        work.found(host)
                    }
                }
                done.leave()
            }.start()
        }
        done.wait()
        return work.answered
    }

    private final class Work: @unchecked Sendable {
        let candidates: [String]
        private let lock = NSLock()
        private var index = 0
        private var hits: Set<String> = []
        init(_ candidates: [String]) { self.candidates = candidates }
        func next() -> String? {
            lock.withLock {
                guard index < candidates.count else { return nil }
                defer { index += 1 }
                return candidates[index]
            }
        }
        func found(_ host: String) { lock.withLock { _ = hits.insert(host) } }
        /// In address order.
        var answered: [String] { lock.withLock { candidates.filter(hits.contains) } }
    }
}
