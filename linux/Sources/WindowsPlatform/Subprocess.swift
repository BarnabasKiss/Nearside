import Foundation
#if canImport(Glibc)
import Glibc
#endif

/// Runs the desktop's helper programs (wl-paste, wl-copy, xclip, gdbus) with posix_spawn and
/// waitpid on the calling thread, never the main one. Not Foundation's Process: it reaps children
/// from a SIGCHLD handler, which the .NET runtime hosting this library also installs.
enum Subprocess {
    /// Runs `args` (the program looked up on PATH) with `input` on stdin: its exit status and
    /// stdout, or nil if it couldn't start or ran past `timeout` (it's then killed). Without
    /// `output`, stdout goes to /dev/null: for programs that leave a child behind holding it
    /// (wl-copy and xclip stay to serve the clipboard).
    static func run(_ args: [String], input: Data? = nil, output: Bool = true, timeout: TimeInterval = 3) -> (status: Int32, output: Data)? {
        guard let child = spawn(args, input: input != nil, output: output) else { return nil }
        let deadline = Date().addingTimeInterval(timeout)
        if let input, let fd = child.stdin {
            // A socket, not a pipe: MSG_NOSIGNAL, so a child that stops reading can't SIGPIPE us.
            input.withUnsafeBytes { buffer in
                var offset = 0
                while offset < buffer.count {
                    let n = send(fd, buffer.baseAddress! + offset, buffer.count - offset, Int32(MSG_NOSIGNAL))
                    if n < 0 && errno == EINTR { continue }
                    guard n > 0 else { break }
                    offset += n
                }
            }
            close(fd)
        }
        var data = Data()
        if let fd = child.stdout {
            defer { close(fd) }
            var buffer = [UInt8](repeating: 0, count: 65536)
            while true {
                let left = Int32(max(0, deadline.timeIntervalSinceNow) * 1000)
                var poller = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
                let ready = poll(&poller, 1, left)
                if ready < 0 && errno == EINTR { continue }
                guard ready > 0 else { break } // timed out
                let n = read(fd, &buffer, buffer.count)
                if n < 0 && errno == EINTR { continue }
                guard n > 0 else { break }
                data.append(buffer, count: n)
            }
        }
        guard let status = wait(child.pid, until: deadline) else {
            kill(child.pid, SIGKILL)
            _ = wait(child.pid, until: .distantFuture)
            return nil
        }
        return (status, data)
    }

    struct Child {
        let pid: pid_t
        let stdin: Int32?
        let stdout: Int32?
    }

    /// Starts `args` with stderr to /dev/null, and stdin and stdout as asked (else /dev/null).
    /// The child gets default signal handling and an empty mask, not this process's (libdispatch's
    /// threads block most signals, and the host ignores SIGPIPE).
    static func spawn(_ args: [String], input: Bool, output: Bool) -> Child? {
        // Sockets rather than pipes: made close-on-exec atomically (Glibc's module has no pipe2),
        // so another thread's child can't inherit them and hold them open.
        var inPair: [Int32] = [-1, -1], outPair: [Int32] = [-1, -1]
        if input, socketpair(AF_UNIX, Int32(SOCK_STREAM.rawValue) | Int32(SOCK_CLOEXEC.rawValue), 0, &inPair) != 0 { return nil }
        if output, socketpair(AF_UNIX, Int32(SOCK_STREAM.rawValue) | Int32(SOCK_CLOEXEC.rawValue), 0, &outPair) != 0 {
            if input { close(inPair[0]); close(inPair[1]) }
            return nil
        }
        var actions = posix_spawn_file_actions_t()
        posix_spawn_file_actions_init(&actions)
        defer { posix_spawn_file_actions_destroy(&actions) }
        if input { posix_spawn_file_actions_adddup2(&actions, inPair[1], 0) } else { posix_spawn_file_actions_addopen(&actions, 0, "/dev/null", O_RDONLY, 0) }
        if output { posix_spawn_file_actions_adddup2(&actions, outPair[1], 1) } else { posix_spawn_file_actions_addopen(&actions, 1, "/dev/null", O_WRONLY, 0) }
        posix_spawn_file_actions_addopen(&actions, 2, "/dev/null", O_WRONLY, 0)

        var attributes = posix_spawnattr_t()
        posix_spawnattr_init(&attributes)
        defer { posix_spawnattr_destroy(&attributes) }
        var none = sigset_t(), all = sigset_t()
        sigemptyset(&none)
        sigfillset(&all)
        posix_spawnattr_setsigmask(&attributes, &none)
        posix_spawnattr_setsigdefault(&attributes, &all)
        posix_spawnattr_setflags(&attributes, Int16(POSIX_SPAWN_SETSIGMASK | POSIX_SPAWN_SETSIGDEF))

        let argv = args.map { strdup($0) } + [nil]
        defer { argv.forEach { free($0) } }
        var pid: pid_t = 0
        let result = posix_spawnp(&pid, args[0], &actions, &attributes, argv, environ)
        if input { close(inPair[1]) }
        if output { close(outPair[1]) }
        guard result == 0 else {
            if input { close(inPair[0]) }
            if output { close(outPair[0]) }
            return nil
        }
        return Child(pid: pid, stdin: input ? inPair[0] : nil, stdout: output ? outPair[0] : nil)
    }

    /// The child's exit status (128 + the signal if killed), or nil if it's still running at `deadline`.
    static func wait(_ pid: pid_t, until deadline: Date) -> Int32? {
        while true {
            var status: Int32 = 0
            let r = waitpid(pid, &status, deadline == .distantFuture ? 0 : WNOHANG)
            if r == pid {
                let signal = status & 0x7f
                return signal == 0 ? (status >> 8) & 0xff : 128 + signal
            }
            if r < 0 {
                if errno == EINTR { continue }
                return -1 // reaped by someone else (ECHILD): its status is lost
            }
            guard Date() < deadline else { return nil }
            usleep(10_000)
        }
    }

    /// Whether `program` is on PATH.
    static func exists(_ program: String) -> Bool {
        let path = ProcessInfo.processInfo.environment["PATH"] ?? "/usr/bin:/bin"
        return path.split(separator: ":").contains { access("\($0)/\(program)", X_OK) == 0 }
    }
}
