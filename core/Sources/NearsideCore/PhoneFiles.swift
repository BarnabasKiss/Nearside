import Foundation
import NativeAdb
import Observation

/// A file or folder in the phone's Download or Documents.
public struct PhoneFile: Identifiable, Equatable, Sendable {
    public var id: String { path }
    public let name: String
    public let path: String
    public let isFolder: Bool
    public let size: Int64
    public let modified: Date

    public init(name: String, path: String, isFolder: Bool, size: Int64, modified: Date) {
        self.name = name; self.path = path; self.isFolder = isFolder; self.size = size; self.modified = modified
    }

    /// Documents, pictures, sound and video open in their app on a click. Anything else (an
    /// installer, a script, an archive) is only shown in its folder: the name comes from the phone.
    public var opensDirectly: Bool { Self.openable.contains((name as NSString).pathExtension.lowercased()) }

    static let openable: Set<String> = [
        "pdf", "txt", "md", "csv", "rtf", "epub",
        "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "odp", "pages", "numbers", "key",
        "jpg", "jpeg", "png", "heic", "heif", "webp", "gif", "avif", "bmp", "tif", "tiff",
        "mp3", "m4a", "aac", "wav", "flac", "ogg", "opus", "mp4", "m4v", "mov", "mkv", "webm",
    ]
}

/// The phone's Download and Documents folders for the Files window, read over adb only while
/// it's open, one folder at a time. Nothing else on the phone can be browsed.
@MainActor
@Observable
public final class PhoneFiles {
    nonisolated public static let roots: [(name: String, path: String)] = [("Download", "/sdcard/Download"), ("Documents", "/sdcard/Documents")]

    public private(set) var folder = roots[0].path
    /// Folders first (by name), then files, newest first.
    public private(set) var entries: [PhoneFile] = []
    public private(set) var loading = false
    /// The folder couldn't be read (the phone went away, or it's gone).
    public private(set) var failed = false
    public private(set) var isOpen = false

    /// Reads a folder on the phone (set by the engine); nil when it couldn't.
    @ObservationIgnored var list: (String) async -> [AdbConnection.Entry]? = { _ in nil }
    @ObservationIgnored private var generation = 0

    public init() {}

    public func open() {
        guard !isOpen else { return }
        isOpen = true
        load()
    }

    public func close() {
        isOpen = false
        entries = []
        generation += 1
    }

    /// Shows that folder, if it's one of the roots or inside one.
    public func go(_ path: String) {
        guard Self.allowed(path) else { return }
        folder = path
        entries = []
        load()
    }

    /// The folder's parent, unless it's a root.
    public func up() {
        guard let root = root, folder != root.path else { return }
        go((folder as NSString).deletingLastPathComponent)
    }

    public func refresh() { load() }

    /// The root the current folder is in.
    public var root: (name: String, path: String)? {
        Self.roots.first { folder == $0.path || folder.hasPrefix($0.path + "/") }
    }

    /// The folder's names from its root down ("Download", "Receipts").
    public var trail: [(name: String, path: String)] {
        guard let root else { return [] }
        var trail = [root]
        var path = root.path
        for name in folder.dropFirst(root.path.count).split(separator: "/") {
            path += "/" + name
            trail.append((String(name), path))
        }
        return trail
    }

    /// The phone came back: read the folder again if the window is open.
    func reconnected() {
        if isOpen { load() }
    }

    private func load() {
        guard isOpen else { return }
        generation += 1
        let asked = generation, path = folder
        loading = true
        Task {
            let listed = await list(path)
            guard asked == generation else { return }
            loading = false
            failed = listed == nil
            entries = Self.entries(listed ?? [], in: path)
        }
    }

    /// Plain files and folders, hidden ones left out, folders first.
    nonisolated static func entries(_ listed: [AdbConnection.Entry], in folder: String) -> [PhoneFile] {
        let shown = listed.filter { !$0.name.hasPrefix(".") && !$0.name.contains("/") && ($0.isFolder || $0.isFile) }
            .map { PhoneFile(name: $0.name, path: folder + "/" + $0.name, isFolder: $0.isFolder, size: Int64($0.size), modified: $0.modified) }
        let folders = shown.filter(\.isFolder).sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        let files = shown.filter { !$0.isFolder }.sorted { $0.modified > $1.modified }
        return folders + files
    }

    /// Only the roots and what's under them, with no "." or ".." on the way.
    nonisolated static func allowed(_ path: String) -> Bool {
        guard roots.contains(where: { path == $0.path || path.hasPrefix($0.path + "/") }) else { return false }
        return !path.split(separator: "/", omittingEmptySubsequences: false).dropFirst()
            .contains { $0.isEmpty || $0 == "." || $0 == ".." }
    }
}
