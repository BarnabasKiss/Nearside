import Foundation
import NearsideCore

/// New screenshots taken on this computer: the screenshot folder (Spectacle's and GNOME's), looked
/// at every 2 s. Only ones taken while it's on count, and each once, after it has stopped growing
/// (as on Windows).
@MainActor final class LinuxScreenshots: ScreenshotWatcher {
    var onNew: ((URL) -> Void)?
    var isOn = false {
        didSet {
            guard isOn != oldValue else { return }
            timer?.invalidate()
            timer = nil
            guard isOn else { return }
            let folder = Self.folder
            since = Date()
            sizes = [:]
            sent = []
            timer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { _ in
                MainActor.assumeIsolated { self.look(in: folder) }
            }
        }
    }
    private var timer: Timer?
    private var since = Date()
    private var sizes: [String: Int] = [:]
    private var sent: Set<String> = []

    /// Spectacle's folder if it was changed in its settings, else Pictures/Screenshots (the
    /// Pictures folder from user-dirs.dirs, as `xdg-user-dir PICTURES` reads it; the subfolder's
    /// name as Spectacle translated it). GNOME uses the same.
    static var folder: URL {
        let home = FileManager.default.homeDirectoryForCurrentUser
        let config = ProcessInfo.processInfo.environment["XDG_CONFIG_HOME"].map { URL(fileURLWithPath: $0) }
            ?? home.appendingPathComponent(".config")
        let spectacle = ini(config.appendingPathComponent("spectaclerc"), group: "ImageSave")
        if let location = spectacle["imageSaveLocation"], let url = URL(string: location), url.isFileURL, !url.path.isEmpty {
            return url
        }
        var pictures = home.appendingPathComponent("Pictures")
        if let dirs = try? String(contentsOf: config.appendingPathComponent("user-dirs.dirs"), encoding: .utf8) {
            for line in dirs.split(separator: "\n") where line.hasPrefix("XDG_PICTURES_DIR=") {
                let value = line.dropFirst("XDG_PICTURES_DIR=".count).trimmingCharacters(in: CharacterSet(charactersIn: "\" "))
                let path = value.replacingOccurrences(of: "$HOME", with: home.path)
                if path.hasPrefix("/"), path != home.path { pictures = URL(fileURLWithPath: path, isDirectory: true) }
            }
        }
        let name = spectacle["translatedScreenshotsFolder"].flatMap { $0.isEmpty || $0.contains("/") ? nil : $0 } ?? "Screenshots"
        return pictures.appendingPathComponent(name, isDirectory: true)
    }

    /// One group's keys from a KDE config file.
    private static func ini(_ url: URL, group: String) -> [String: String] {
        guard let text = try? String(contentsOf: url, encoding: .utf8) else { return [:] }
        var values: [String: String] = [:]
        var inGroup = false
        for line in text.split(separator: "\n").map({ $0.trimmingCharacters(in: .whitespaces) }) {
            if line.hasPrefix("[") { inGroup = line == "[\(group)]"; continue }
            guard inGroup, let equals = line.firstIndex(of: "=") else { continue }
            values[String(line[..<equals])] = String(line[line.index(after: equals)...])
        }
        return values
    }

    private func look(in folder: URL) {
        let fm = FileManager.default
        guard let names = try? fm.contentsOfDirectory(atPath: folder.path) else { return }
        for name in names where !sent.contains(name) && ["png", "jpg", "jpeg"].contains((name as NSString).pathExtension.lowercased()) {
            let url = folder.appendingPathComponent(name)
            // Linux filesystems may not report a creation time: the last change stands in for it.
            guard let attributes = try? fm.attributesOfItem(atPath: url.path),
                  attributes[.type] as? FileAttributeType == .typeRegular,
                  let created = (attributes[.creationDate] ?? attributes[.modificationDate]) as? Date, created >= since,
                  let size = (attributes[.size] as? NSNumber)?.intValue, size > 0 else { continue }
            // Check it held still for one look.
            if sizes[name] == size {
                sent.insert(name)
                sizes[name] = nil
                onNew?(url)
            } else {
                sizes[name] = size
            }
        }
    }
}
