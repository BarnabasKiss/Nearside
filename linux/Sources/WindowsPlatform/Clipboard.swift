import Foundation
import NearsideCore
#if canImport(Glibc)
import Glibc
#endif

/// The clipboard through wl-clipboard on Wayland (xclip on X11), whose programs read it while
/// Nearside has no window focused: wl-paste uses the compositor's data-control protocol (KWin,
/// wlroots, and GNOME 47+ have it). On Wayland `wl-paste --watch` says when it changes; elsewhere,
/// or if watching fails, it's polled every 0.5 s (as Windows polls its sequence number).
/// The programs run on a serial queue; copies reach `onCopy` on the main actor.
@MainActor final class LinuxClipboard: Clipboard {
    private let onCopy: @MainActor (String) -> Void
    private let io: ClipboardIO
    init(onCopy: @escaping @MainActor (String) -> Void) {
        self.onCopy = onCopy
        io = ClipboardIO(wayland: ProcessInfo.processInfo.environment["WAYLAND_DISPLAY"].map { !$0.isEmpty } ?? false)
    }

    func start() {
        let onCopy = onCopy
        io.start { text in
            DispatchQueue.main.async { MainActor.assumeIsolated { onCopy(text) } }
        }
    }

    func write(_ text: String) { io.write(text) }
}

/// The clipboard's programs, and what was last seen on it. Used only on `queue`.
final class ClipboardIO: @unchecked Sendable {
    private let wayland: Bool
    private let queue = DispatchQueue(label: "nearside.clipboard")
    private let log = Log("clipboard")
    private var onCopy: (@Sendable (String) -> Void)?
    /// The text last on the clipboard: ours (written from the phone) or a copy already sent. Not
    /// sent again, so a write isn't reported back, nor Klipper offering the same text again
    /// after the app that copied it quits.
    private var last: String?
    private var polling = false
    private var pollTimer: DispatchSourceTimer?

    init(wayland: Bool) { self.wayland = wayland }

    func start(_ onCopy: @escaping @Sendable (String) -> Void) {
        queue.async { [self] in
            self.onCopy = onCopy
            if wayland {
                guard Subprocess.exists("wl-paste"), Subprocess.exists("wl-copy") else {
                    log.error("wl-clipboard isn't installed (wl-paste, wl-copy): the clipboard isn't synced")
                    return
                }
                Thread.detachNewThread { [self] in watch() }
            } else {
                guard Subprocess.exists("xclip") else {
                    log.error("xclip isn't installed: the clipboard isn't synced")
                    return
                }
                startPolling()
            }
        }
    }

    func write(_ text: String) {
        queue.async { [self] in
            last = text
            let program = wayland ? ["wl-copy", "--type", "text/plain;charset=utf-8"] : ["xclip", "-selection", "clipboard", "-in"]
            // No stdout: both leave a process behind serving the text, which would hold it open.
            if Subprocess.run(program, input: Data(text.utf8), output: false)?.status != 0 {
                log.error("couldn't write the clipboard with \(program[0])")
            }
        }
    }

    // MARK: Watching

    /// Runs `wl-paste --watch` on this (its own) thread, a line from it per change. It runs its
    /// command once at the start too, for what's on the clipboard already: that one isn't sent (as
    /// Windows starts from the current sequence number). Restarted if it stops; if it can't watch
    /// (no data-control in the compositor), polled instead.
    private func watch() {
        // The command drains the copy wl-paste hands it, then prints a line. With Nearside gone,
        // the line can't be written: it stops wl-paste, rather than leave it behind. setpriv stops
        // it at once (when this thread, which never ends, goes with the process).
        let command = "trap '' PIPE; cat >/dev/null; echo || kill $PPID"
        let reaper = Subprocess.exists("setpriv") ? ["setpriv", "--pdeathsig", "TERM"] : []
        var quickFailures = 0
        while true {
            let started = Date()
            guard let child = Subprocess.spawn(reaper + ["wl-paste", "--watch", "sh", "-c", command], input: false, output: true),
                  let fd = child.stdout else { break }
            var first = true
            var buffer = [UInt8](repeating: 0, count: 256)
            while true {
                let n = Glibc.read(fd, &buffer, buffer.count)
                if n < 0 && errno == EINTR { continue }
                guard n > 0 else { break }
                let primed = !first
                first = false
                queue.async { [self] in look(report: primed) }
            }
            close(fd)
            _ = Subprocess.wait(child.pid, until: .distantFuture)
            if Date().timeIntervalSince(started) < 5 {
                quickFailures += 1
                guard quickFailures < 3 else { break }
            } else {
                quickFailures = 0
            }
            log.notice("wl-paste --watch stopped; starting it again")
            sleep(1)
        }
        log.notice("can't watch the clipboard (does the compositor have data-control?): polling it")
        queue.async { [self] in startPolling() }
    }

    /// Reads the clipboard every 0.5 s, sending text that differs from the last seen.
    private func startPolling() {
        guard !polling else { return }
        polling = true
        last = read() // what's there at the start isn't sent
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + 0.5, repeating: 0.5, leeway: .milliseconds(100))
        timer.setEventHandler { [self] in look(report: true) }
        timer.resume()
        pollTimer = timer
    }

    /// Reads the clipboard after a change and sends its text if it's new (or, with `report`
    /// false, only notes it). A burst of changes reads it once each; all but the first find it seen.
    private func look(report: Bool) {
        guard let text = read(), text != last else { return }
        last = text
        if report, !text.isEmpty { onCopy?(text) }
    }

    /// The clipboard's text: nil if it has none, can't be read, or is private.
    private func read() -> String? {
        let types: [String]
        if wayland {
            guard let list = Subprocess.run(["wl-paste", "--list-types"]), list.status == 0 else { return nil } // empty
            types = String(decoding: list.output, as: UTF8.self).split(separator: "\n").map(String.init)
        } else {
            guard let list = Subprocess.run(["xclip", "-selection", "clipboard", "-out", "-target", "TARGETS"]), list.status == 0 else { return nil }
            types = String(decoding: list.output, as: UTF8.self).split(separator: "\n").map(String.init)
        }
        guard !isPrivate(types) else {
            last = nil
            return nil
        }
        // Text only: not a picture, nor a file manager's copied files.
        guard let type = ["text/plain;charset=utf-8", "UTF8_STRING", "text/plain"].first(where: types.contains) else { return nil }
        guard let data = fetch(type), let text = String(data: data, encoding: .utf8) else { return nil }
        return text
    }

    private func fetch(_ type: String) -> Data? {
        let program = wayland ? ["wl-paste", "--no-newline", "--type", type] : ["xclip", "-selection", "clipboard", "-out", "-target", type]
        guard let result = Subprocess.run(program), result.status == 0 else { return nil }
        return result.output
    }

    /// A password manager's copy (KeePassXC, KWallet, Bitwarden...), kept out of Klipper's history
    /// with KDE's hint: not sent, as the Mac skips concealed ones and Windows the excluded formats.
    /// Fails closed: a hint that can't be read counts as private.
    private func isPrivate(_ types: [String]) -> Bool {
        guard types.contains("x-kde-passwordManagerHint") else { return false }
        guard let hint = fetch("x-kde-passwordManagerHint") else { return true }
        let value = String(decoding: hint, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        return value == "secret" || value.isEmpty
    }
}
