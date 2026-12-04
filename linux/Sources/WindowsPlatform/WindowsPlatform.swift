import Foundation
import NearsideCore
import CLinux
#if canImport(Glibc)
import Glibc
#endif

// The engine's view of a Linux computer: the clipboard, screenshots, downloads and network changes
// here; notifications, video and sound from whoever runs the engine (the app's bridge), as on Windows.
//
// It's called WindowsPlatform, in a module of that name, because the bridge
// (windows/Sources/NearsideBridge, symlinked into this package unchanged) does `import
// WindowsPlatform` and `WindowsPlatform()`. Keeping the names keeps the bridge upstream's: its
// changes come in with no edits here.

public final class WindowsPlatform: Platform, @unchecked Sendable {
    /// The decoder; nil where there's no video (a console tool).
    public var videoDecoder: ((DisplayWire.Codec) -> any VideoDecoding)?
    /// Plays a phone window's sound; none if not set.
    public var audioOutput: (() -> any AudioOutput)?
    /// This computer's microphone; none if not set.
    public var microphone: (() -> any Microphone)?
    /// Shows the phone's notifications; printed (app name only) if not set.
    public var notifications: (@MainActor () -> any SystemNotifications)?
    public init() {}

    /// The name System Settings → About shows: the "pretty" hostname hostnamectl keeps in
    /// /etc/machine-info, else the host name.
    public var computerName: String {
        if let info = try? String(contentsOfFile: "/etc/machine-info", encoding: .utf8) {
            for line in info.split(separator: "\n") where line.hasPrefix("PRETTY_HOSTNAME=") {
                var value = line.dropFirst("PRETTY_HOSTNAME=".count).trimmingCharacters(in: .whitespaces)
                if value.count >= 2, let quote = value.first, quote == "\"" || quote == "'", value.last == quote {
                    value = String(value.dropFirst().dropLast())
                }
                value = value.replacingOccurrences(of: "\\\"", with: "\"").replacingOccurrences(of: "\\\\", with: "\\")
                if !value.isEmpty { return value }
            }
        }
        var name = [CChar](repeating: 0, count: 256)
        if gethostname(&name, name.count - 1) == 0, name[0] != 0 { return cString(name) }
        return "Linux"
    }
    /// Sent in the helper hello, only for the phone's wording. Upstream's phone app knows "windows"
    /// (→ "your PC") and treats anything else as a Mac ("Connected to your Mac"), so a Linux PC
    /// says it's a PC until the phone app learns "linux" (android/.../helper/Main.kt, desktopKind).
    public var osName: String? { "windows" }
    /// The phone app's versionCode, from phone-app.version next to the app (beside phone-app.apk):
    /// an older phone app is updated to it. None in development builds.
    public var bundledPhoneAppVersion: Int? {
        for folder in Self.appFolders {
            guard let text = try? String(contentsOf: folder.appendingPathComponent("phone-app.version"), encoding: .utf8) else { continue }
            if let version = Int(text.trimmingCharacters(in: .whitespacesAndNewlines)), version > 0 { return version }
        }
        return nil
    }

    /// The app's folder: the running program's (the C# app's apphost), then this library's (the
    /// same folder, unless the app runs under `dotnet Nearside.dll`).
    static var appFolders: [URL] {
        var folders: [URL] = []
        if let exe = try? FileManager.default.destinationOfSymbolicLink(atPath: "/proc/self/exe") {
            folders.append(URL(fileURLWithPath: exe).deletingLastPathComponent())
        }
        // This library's path, from the process's mappings (Glibc's module has no dladdr).
        if let maps = try? String(contentsOfFile: "/proc/self/maps", encoding: .utf8),
           let line = maps.split(separator: "\n").first(where: { $0.hasSuffix("/libNearsideBridge.so") }),
           let slash = line.firstIndex(of: "/") {
            let folder = URL(fileURLWithPath: String(line[slash...])).deletingLastPathComponent()
            if !folders.contains(folder) { folders.append(folder) }
        }
        return folders
    }

    @MainActor public func makeClipboard(onCopy: @escaping @MainActor (String) -> Void) -> any Clipboard { LinuxClipboard(onCopy: onCopy) }
    @MainActor public func makeNotifications() -> any SystemNotifications { notifications?() ?? PrintedNotifications() }
    @MainActor public func makeScreenshotWatcher() -> any ScreenshotWatcher { LinuxScreenshots() }
    @MainActor public func watchReachability(_ changed: @escaping @MainActor () -> Void) { Reachability.watch(changed) }

    /// Opens the folder in the file manager (Dolphin, Nautilus...) with the file selected, through
    /// org.freedesktop.FileManager1: only an existing local file.
    @MainActor public func reveal(_ url: URL) {
        guard url.isFileURL else { return }
        let path = url.standardizedFileURL.path
        guard path.hasPrefix("/"), FileManager.default.fileExists(atPath: path) else { return }
        // Every byte but unreserved ones and "/" escaped: nothing in the URI can end gdbus's
        // GVariant text (quotes, backslashes) or split it.
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~/")
        guard let escaped = path.addingPercentEncoding(withAllowedCharacters: allowed) else { return }
        let uri = "file://" + escaped
        DispatchQueue.global().async {
            let shown = Subprocess.run(["gdbus", "call", "--session", "--dest", "org.freedesktop.FileManager1",
                                        "--object-path", "/org/freedesktop/FileManager1",
                                        "--method", "org.freedesktop.FileManager1.ShowItems", "['\(uri)']", "''"], timeout: 10)
            // No file manager on the bus: open the folder instead.
            if shown?.status != 0 {
                let folder = "file://" + ((escaped as NSString).deletingLastPathComponent)
                _ = Subprocess.run(["xdg-open", folder], output: false, timeout: 10)
            }
        }
    }

    /// Marks a file as downloaded: the `user.xdg.origin.url` attribute browsers set (file managers
    /// show it), and no execute permission, which is what keeps a file from running on Linux.
    /// A filesystem without user attributes (tmpfs, some network ones) still counts as marked: the
    /// permission is the part that matters, and failing would delete every file received there.
    public func markDownloaded(_ url: URL) -> Bool {
        let path = url.path
        var info = stat()
        guard stat(path, &info) == 0, info.st_mode & S_IFMT == S_IFREG else { return false }
        if info.st_mode & 0o111 != 0, chmod(path, info.st_mode & 0o7666) != 0 { return false }
        let origin = "about:internet"
        if setxattr(path, "user.xdg.origin.url", origin, origin.utf8.count, 0) != 0 {
            return errno == ENOTSUP || errno == EOPNOTSUPP
        }
        return true
    }

    public var preferredCodec: DisplayWire.Codec { .h264 }
    public func makeVideoDecoder(codec: DisplayWire.Codec) -> any VideoDecoding {
        guard let videoDecoder else { fatalError("no video in the console") }
        return videoDecoder(codec)
    }
    public func makeAudioOutput() -> any AudioOutput { audioOutput?() ?? NoSound() }
    public func makeMicrophone() -> any Microphone { microphone?() ?? NoMicrophone() }
    /// Linux asks nothing up front (PipeWire has no prompt outside Flatpak): a denied microphone
    /// shows as the capture failing to start.
    public func microphoneAllowed() async -> Bool { microphone != nil }
}

/// A NUL-terminated C string in a buffer.
func cString(_ buffer: [CChar]) -> String {
    String(decoding: buffer.prefix { $0 != 0 }.map { UInt8(bitPattern: $0) }, as: UTF8.self)
}

@MainActor final class PrintedNotifications: SystemNotifications {
    var onDismiss: ((String) -> Void)?
    var onOpen: ((String) -> Void)?
    var onAction: ((String, Int, String?) -> Void)?
    var onOpenOnMac: ((String, String, String) -> Void)?
    func activate() {}
    func show(key: String, package: String, app: String, title: String, text: String,
              iconPNG: Data?, actions: [PhoneNotification.Action], quiet: Bool) {
        print("notification from \(app)\(quiet ? " (quiet)" : "")") // contents not printed: they're personal
    }
    func showLocal(id: String, title: String, body: String, button: String?) { print("local notification: \(title)") }
    func remove(key: String) {}
    func reconcile() {}
    func keepOnly(_ keys: Set<String>) {}
    func removeAll() {}
}

/// No sound player set: dropped.
final class NoSound: AudioOutput, @unchecked Sendable {
    func configure(sampleRate: Int, channels: Int) {}
    func play(_ packet: Data, ptsMicros: Int64, receivedMicros: Int64) {}
    func silence() {}
    var stats: (packets: Int, underruns: Int, dropped: Int, buffered: Int) { (0, 0, 0, 0) }
    func stop() {}
}

/// No microphone here: apps on the phone record from the phone's.
final class NoMicrophone: Microphone, @unchecked Sendable {
    var onChunk: (Data) -> Void = { _ in }
    func want(_ on: Bool) {}
    func start() -> Bool { false }
    func stop() {}
}
